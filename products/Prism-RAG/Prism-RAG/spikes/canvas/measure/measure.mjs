// Measures the canvas prototype in a headless browser and checks the acceptance points of WP-0.8.
// Build first (npm run build), then: npm run measure
// Writes measure/results.json and prints the tables that go into REPORT.md.
import { createServer } from 'node:http';
import { readFile, writeFile, mkdir, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

import { chromium } from 'playwright';

const here = path.dirname(fileURLToPath(import.meta.url));
const dist = path.join(here, '..', 'dist');
const sizes = [50, 100, 200];

// 1 is this machine as it is; 4 slows the processor fourfold, which stands for a mid-range laptop.
const profiles = [
  { name: 'this machine', cpuThrottle: 1 },
  { name: 'processor slowed 4x', cpuThrottle: 4 },
];

const mediaTypes = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.map': 'application/json' };

/** Serves the built prototype, so that what is measured is the production build. */
async function serve() {
  const server = createServer(async (request, response) => {
    const requested = new URL(request.url ?? '/', 'http://localhost').pathname;
    const file = path.join(dist, requested === '/' ? 'index.html' : requested);
    try {
      const body = await readFile(file);
      response.writeHead(200, { 'content-type': mediaTypes[path.extname(file)] ?? 'application/octet-stream' });
      response.end(body);
    } catch {
      response.writeHead(404).end();
    }
  });
  await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
  return { server, origin: `http://127.0.0.1:${server.address().port}` };
}

/** Starts and stops a recorder of animation frames in the page. */
async function startFrames(page) {
  await page.evaluate(() => {
    window.__frames = [];
    const tick = (time) => {
      window.__frames.push(time);
      window.__frameHandle = requestAnimationFrame(tick);
    };
    window.__frameHandle = requestAnimationFrame(tick);
  });
}

async function stopFrames(page) {
  const frames = await page.evaluate(() => {
    cancelAnimationFrame(window.__frameHandle);
    return window.__frames;
  });
  const gaps = frames
    .slice(1)
    .map((time, index) => time - frames[index])
    .sort((a, b) => a - b);
  const elapsed = frames.at(-1) - frames[0];
  return {
    framesPerSecond: Math.round(((frames.length - 1) / elapsed) * 1000 * 10) / 10,
    slowestFrameMs: Math.round(gaps.at(-1) * 10) / 10,
    p95FrameMs: Math.round(gaps[Math.floor(gaps.length * 0.95)] * 10) / 10,
  };
}

/** Waits for the next animation frame, so that every pointer move gets a frame to be rendered in. */
const nextFrame = (page) => page.evaluate(() => new Promise((resolve) => requestAnimationFrame(() => resolve())));

/** Drags from a point by small steps, one step per frame. */
async function drag(page, from, steps, stepX, stepY) {
  await page.mouse.move(from.x, from.y);
  await page.mouse.down();
  for (let step = 1; step <= steps; step++) {
    await page.mouse.move(from.x + step * stepX, from.y + step * stepY);
    await nextFrame(page);
  }
  await page.mouse.up();
  await nextFrame(page);
}

async function centreOf(page, nodeId) {
  const box = await page.locator(`.react-flow__node[data-id="${nodeId}"]`).boundingBox();
  return { x: box.x + box.width / 2, y: box.y + box.height / 2 };
}

const state = (page) =>
  page.evaluate(() => {
    const { nodes, edges, focusedId, connectingFrom, undoStack } = window.__canvas.getState();
    return { nodes, edges, focusedId, connectingFrom, undoSteps: undoStack.length };
  });

async function open(browser, origin, nodeCount, cpuThrottle, video) {
  const context = await browser.newContext({
    viewport: { width: 1440, height: 900 },
    ...(video
      ? { recordVideo: { dir: path.join(here, 'recordings', 'raw'), size: { width: 1440, height: 900 } } }
      : {}),
  });
  const page = await context.newPage();
  const session = await context.newCDPSession(page);
  await session.send('Emulation.setCPUThrottlingRate', { rate: cpuThrottle });
  await page.goto(`${origin}/?nodes=${nodeCount}&edges=${Math.round(nodeCount * 1.5)}`);
  await page.waitForFunction(() => window.__canvasReady !== undefined);
  return { context, page, session };
}

async function measure(browser, origin, nodeCount, profile) {
  const { context, page, session } = await open(browser, origin, nodeCount, profile.cpuThrottle, false);

  // The time from the start of navigation to two frames after the canvas reported that it is ready: the
  // median of three loads.
  const opens = [Math.round(await page.evaluate(() => window.__canvasReady))];
  for (let run = 0; run < 2; run++) {
    await page.reload();
    await page.waitForFunction(() => window.__canvasReady !== undefined);
    opens.push(Math.round(await page.evaluate(() => window.__canvasReady)));
  }
  const openMs = opens.sort((a, b) => a - b)[1];
  const rendered = await page.locator('.react-flow__node').count();
  const edges = await page.locator('.react-flow__edge').count();

  const node = await centreOf(page, 'n1');
  await startFrames(page);
  await drag(page, node, 120, 2, 1);
  const dragging = await stopFrames(page);

  // The top-left corner of the viewport is empty after the fit, so a drag from there pans the canvas.
  await startFrames(page);
  await drag(page, { x: 12, y: 12 }, 120, 3, 2);
  const panning = await stopFrames(page);

  await session.send('HeapProfiler.collectGarbage');
  await session.send('Performance.enable');
  const { metrics } = await session.send('Performance.getMetrics');
  const heapMb = Math.round((metrics.find((metric) => metric.name === 'JSHeapUsedSize').value / 1024 / 1024) * 10) / 10;

  await context.close();
  return {
    nodes: nodeCount,
    renderedNodes: rendered,
    renderedEdges: edges,
    profile: profile.name,
    openMs,
    openRunsMs: opens,
    dragging,
    panning,
    heapMb,
  };
}

/** Dragging one node must render that node and the edges that touch it, and nothing else. */
async function checkRenders(browser, origin) {
  const { context, page } = await open(browser, origin, 100, 1, false);
  const before = await state(page);
  const touching = before.edges
    .filter((edge) => edge.source === 'n10' || edge.target === 'n10')
    .map((edge) => edge.id)
    .sort();

  const node = await centreOf(page, 'n10');
  await page.mouse.move(node.x, node.y);
  await page.mouse.down();
  await page.mouse.move(node.x + 4, node.y + 4);
  await nextFrame(page);
  // Selecting the node on the first move renders it once more; the counters start after that.
  await page.evaluate(() => (window.__renders = { nodes: {}, edges: {} }));
  for (let step = 2; step <= 40; step++) {
    await page.mouse.move(node.x + step * 4, node.y + step * 2);
    await nextFrame(page);
  }
  const renders = await page.evaluate(() => window.__renders);
  await page.mouse.up();
  await context.close();

  const renderedNodes = Object.keys(renders.nodes).sort();
  const renderedEdges = Object.keys(renders.edges).sort();
  return {
    renderedNodes,
    nodeRenders: renders.nodes,
    renderedEdges,
    edgesTouchingTheNode: touching,
    pass: renderedNodes.every((id) => id === 'n10') && renderedEdges.every((id) => touching.includes(id)),
  };
}

/** Select, move, connect, delete and undo, with the keyboard alone. */
async function checkKeyboard(browser, origin) {
  const { context, page } = await open(browser, origin, 100, 1, true);
  const steps = [];
  await page.focus('[data-testid="canvas"]');

  await page.keyboard.press('ArrowRight');
  const first = await state(page);
  steps.push({ step: 'an arrow key selects a node', pass: first.focusedId !== null, detail: first.focusedId });

  await page.keyboard.press('ArrowRight');
  const second = await state(page);
  steps.push({
    step: 'the next arrow key moves the selection to a neighbour',
    pass: second.focusedId !== null && second.focusedId !== first.focusedId,
    detail: second.focusedId,
  });

  const positionBefore = second.nodes.find((node) => node.id === second.focusedId).position;
  await page.keyboard.press('Alt+ArrowDown');
  await page.keyboard.press('Alt+Shift+ArrowRight');
  const moved = await state(page);
  const positionAfter = moved.nodes.find((node) => node.id === second.focusedId).position;
  steps.push({
    step: 'Alt and an arrow key move the node',
    pass: positionAfter.y === positionBefore.y + 16 && positionAfter.x === positionBefore.x + 64,
    detail: `${JSON.stringify(positionBefore)} -> ${JSON.stringify(positionAfter)}`,
  });

  // Connect the selected node to another one. The first neighbour is usually connected already, so the
  // keyboard walks on until it reaches a node that is not, and the canvas says so each time.
  const source = moved.focusedId;
  let connected = moved;
  let target = null;
  const announcements = [];
  for (let distance = 1; distance <= 6 && connected.edges.length === moved.edges.length; distance++) {
    await page.keyboard.press('c');
    const connecting = await state(page);
    if (connecting.connectingFrom !== source) {
      break;
    }
    for (let press = 0; press < distance; press++) {
      await page.keyboard.press('ArrowRight');
    }
    target = (await state(page)).focusedId;
    await page.keyboard.press('Enter');
    announcements.push(await page.locator('[data-testid="status"]').textContent());
    connected = await state(page);

    // Back to the source for the next attempt, with the keyboard.
    for (let press = 0; press < distance && connected.edges.length === moved.edges.length; press++) {
      await page.keyboard.press('ArrowLeft');
    }
  }
  steps.push({
    step: 'C, the arrow keys and Enter connect two nodes',
    pass:
      connected.connectingFrom === null &&
      connected.edges.length === moved.edges.length + 1 &&
      connected.edges.some((edge) => edge.source === source && edge.target === target),
    detail: `${source} -> ${target}`,
  });
  steps.push({
    step: 'every attempt is announced in a live region',
    pass:
      announcements.length > 0 &&
      announcements.at(-1).startsWith('Connected') &&
      announcements.slice(0, -1).every((text) => text.endsWith('are already connected.')),
    detail: announcements.join(' / '),
  });

  await page.keyboard.press('Delete');
  const deleted = await state(page);
  steps.push({
    step: 'Delete removes the selected node and its edges',
    pass:
      deleted.nodes.length === connected.nodes.length - 1 &&
      deleted.edges.every((edge) => edge.source !== target && edge.target !== target),
    detail: target,
  });

  await page.keyboard.press('Control+z');
  const undone = await state(page);
  steps.push({
    step: 'Control+Z brings it back',
    pass: undone.nodes.length === connected.nodes.length && undone.edges.length === connected.edges.length,
    detail: `${undone.nodes.length} nodes, ${undone.edges.length} edges`,
  });

  await page.keyboard.press('Escape');
  await context.close();

  // The recording is complete once the context is closed; it is kept under a name that does not change.
  await page.video().saveAs(path.join(here, 'recordings', 'keyboard.webm'));
  await rm(path.join(here, 'recordings', 'raw'), { recursive: true, force: true });
  return { steps, pass: steps.every((step) => step.pass), recording: 'measure/recordings/keyboard.webm' };
}

/** A child cannot be dragged out of its container, and moving the container moves its children. */
async function checkContainer(browser, origin) {
  const { context, page } = await open(browser, origin, 50, 1, false);
  const steps = [];
  const child = 'loop-c0';
  const before = await state(page);
  const container = before.nodes.find((node) => node.id === 'loop');
  const childBefore = before.nodes.find((node) => node.id === child).position;

  // Far up and to the left, well beyond the container.
  await drag(page, await centreOf(page, child), 30, -20, -20);
  const dragged = await state(page);
  const childAfter = dragged.nodes.find((node) => node.id === child).position;
  steps.push({
    step: 'a child dragged beyond its container stops at the edge',
    pass:
      childAfter.x === 0 && childAfter.y === 0 && (childAfter.x !== childBefore.x || childAfter.y !== childBefore.y),
    detail: `${JSON.stringify(childBefore)} -> ${JSON.stringify(childAfter)}`,
  });

  const childScreenBefore = await centreOf(page, child);
  // The container is grabbed in the strip below its children, which is the only part of it they never cover.
  const containerBox = await page.locator('.react-flow__node[data-id="loop"]').boundingBox();
  await drag(
    page,
    { x: containerBox.x + containerBox.width / 2, y: containerBox.y + containerBox.height * (192 / 208) },
    20,
    4,
    3,
  );
  const moved = await state(page);
  const containerAfter = moved.nodes.find((node) => node.id === 'loop').position;
  const childRelative = moved.nodes.find((node) => node.id === child).position;
  const childScreenAfter = await centreOf(page, child);
  const containerBoxAfter = await page.locator('.react-flow__node[data-id="loop"]').boundingBox();
  const containerMoved = { x: containerBoxAfter.x - containerBox.x, y: containerBoxAfter.y - containerBox.y };
  steps.push({
    step: 'moving the container moves its children with it',
    pass:
      (containerAfter.x !== container.position.x || containerAfter.y !== container.position.y) &&
      childRelative.x === childAfter.x &&
      childRelative.y === childAfter.y &&
      // The child moves on screen exactly as far as its container did.
      containerMoved.x > 40 &&
      Math.abs(childScreenAfter.x - childScreenBefore.x - containerMoved.x) < 1 &&
      Math.abs(childScreenAfter.y - childScreenBefore.y - containerMoved.y) < 1,
    detail: `container ${JSON.stringify(container.position)} -> ${JSON.stringify(containerAfter)}; the child moved ${Math.round(childScreenAfter.x - childScreenBefore.x)} by ${Math.round(childScreenAfter.y - childScreenBefore.y)} px on screen and stayed at ${JSON.stringify(childRelative)} inside`,
  });

  await page.keyboard.press('Control+z');
  await context.close();
  return { steps, pass: steps.every((step) => step.pass) };
}

const { server, origin } = await serve();
const browser = await chromium.launch();
try {
  // One load that is thrown away, so that the first measured load does not pay for starting the browser.
  await (await open(browser, origin, 50, 1, false)).context.close();

  const measurements = [];
  for (const profile of profiles) {
    for (const size of sizes) {
      measurements.push(await measure(browser, origin, size, profile));
    }
  }

  const results = {
    measuredAt: new Date().toISOString(),
    machine: {
      processor: os.cpus()[0].model,
      logicalProcessors: os.cpus().length,
      memoryGb: Math.round(os.totalmem() / 1024 ** 3),
      platform: `${os.type()} ${os.release()}`,
      node: process.version,
    },
    browser: `Chromium ${browser.version()} (headless)`,
    measurements,
    renders: await checkRenders(browser, origin),
    keyboard: await checkKeyboard(browser, origin),
    container: await checkContainer(browser, origin),
  };

  await mkdir(here, { recursive: true });
  await writeFile(path.join(here, 'results.json'), `${JSON.stringify(results, null, 2)}\n`);

  console.log(
    '| Nodes | Profile | Open (ms) | Drag (frames/s) | Slowest drag frame (ms) | Pan (frames/s) | Slowest pan frame (ms) | Heap (MB) |',
  );
  console.log('|---|---|---|---|---|---|---|---|');
  for (const row of measurements) {
    console.log(
      `| ${row.nodes} | ${row.profile} | ${row.openMs} | ${row.dragging.framesPerSecond} | ${row.dragging.slowestFrameMs} | ${row.panning.framesPerSecond} | ${row.panning.slowestFrameMs} | ${row.heapMb} |`,
    );
  }
  console.log(`\nDragging one node renders only that node and its edges: ${results.renders.pass ? 'pass' : 'FAIL'}`);
  console.log(
    `  nodes rendered: ${JSON.stringify(results.renders.nodeRenders)}; edges rendered: ${results.renders.renderedEdges.length} of ${results.renders.edgesTouchingTheNode.length} that touch it`,
  );
  for (const check of [results.keyboard, results.container]) {
    for (const step of check.steps) {
      console.log(`${step.pass ? 'pass' : 'FAIL'}: ${step.step} (${step.detail})`);
    }
  }
  process.exitCode = results.renders.pass && results.keyboard.pass && results.container.pass ? 0 : 1;
} finally {
  await browser.close();
  server.close();
}
