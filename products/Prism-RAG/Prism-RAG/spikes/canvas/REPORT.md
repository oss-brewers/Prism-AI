# WP-0.8 — Canvas on the React graph library: validation report

**Date:** 2026-11-25 · **Status:** measured, awaiting review · **Verdict:** every acceptance measure passes; the library stays.

This folder is a throw-away prototype. It is not part of the workspace build and nothing in the product imports it. Its purpose was to find out, before the editor is built in WP-6.15, whether `@xyflow/react` meets the performance target of NFR-PERF-020 and how three design points should be settled: container nodes, keyboard-only operation and the shape of the editor store.

## 1. What was built

| Part | File | Content |
|---|---|---|
| Graph generator | `src/graph.ts` | Graphs of a given size: a chain that keeps the graph connected, extra forward edges up to 1.5 edges per node, and one container node (a loop body) with four child nodes confined to it. The generator is seeded, so every run measures the same graph |
| Node cards | `src/nodes.tsx` | A custom card with a title, three settings lines and typed handles; a container card; an edge with a render counter |
| Automatic layout | `src/layout.ts` | `@dagrejs/dagre`, left to right. A container is one box to the layout; its children keep their place inside it |
| Editor store | `src/store.ts` | A Zustand store that holds the canvas document, the keyboard focus and a history of patches for undo and redo |
| Keyboard model | `src/keyboard.ts` | Focus navigation by direction, moving a node, a connect mode, delete, duplicate, undo and redo |
| Page | `src/App.tsx` | The canvas with pan, zoom, drag, connect, minimap and a live region for announcements |
| Measurement harness | `measure/measure.mjs` | A Playwright script that serves the production build, measures it in headless Chromium and checks every acceptance point |

Versions: `@xyflow/react` 13.0.3, `@dagrejs/dagre` 3.1.3, `zustand` 5.1.0, React 19.3.1, Vite 8.3.8, Playwright 1.65.1.

## 2. How it was measured

- The **production build** is measured, served from `dist/` by the harness.
- **Open time** is the time from the start of navigation to two animation frames after the library reports that it is ready, when every node has been measured and painted. It is the median of three loads, after one load that is thrown away.
- **Frames per second** are counted with `requestAnimationFrame` while the pointer drags a node, or the pane, for 120 steps, one step per frame. Headless Chromium paints at most 60 frames a second, so 60 is the ceiling of this measure, not the limit of the canvas. The slowest single frame is reported beside the rate, because a rate near 60 can hide one long frame.
- **Memory** is the JavaScript heap in use after a forced garbage collection.
- **Renders** are counted by the node and edge components themselves. The harness resets the counters, drags one node for 39 pointer moves and reads the counters back.
- Two **processor profiles** are measured: the machine as it is, and the processor slowed fourfold through the browser's own throttling. The second stands in for the "mid-range laptop" of NFR-PERF-020.

Machine: Intel Core i7-12700H (20 logical processors), 32 GB, Windows 11, Node.js 22.23.5, Chromium 159 headless, viewport 1440 × 900.

## 3. Measurements

Every graph was shown whole (`fitView`), so every node and edge was on screen and rendered.

| Nodes | Edges | Profile | Open, ms (three loads) | Drag, frames/s | Slowest drag frame, ms | Pan, frames/s | Slowest pan frame, ms | Heap, MB |
|---|---|---|---|---|---|---|---|---|
| 50 | 75 | This machine | 113 (95, 113, 208) | 60 | 16.8 | 60 | 16.8 | 6.4 |
| 100 | 150 | This machine | 163 (114, 163, 187) | 60 | 16.8 | 60 | 16.8 | 7.9 |
| 200 | 300 | This machine | 198 (197, 198, 250) | 60 | 16.8 | 60 | 16.8 | 11.1 |
| 50 | 75 | Processor slowed 4× | 429 (364, 429, 707) | 58.7 | 116.7 | 60 | 16.8 | 6.4 |
| 100 | 150 | Processor slowed 4× | 583 (542, 583, 850) | 59.0 | 33.4 | 60 | 16.8 | 7.9 |
| 200 | 300 | Processor slowed 4× | 1,046 (1,028, 1,046, 1,474) | 60 | 16.8 | 59.7 | 33.4 | 11.1 |

The raw figures are in `measure/results.json`. The figures vary a little from run to run: across the four full runs made on this day, the open time for 100 nodes was between 114 and 199 ms unthrottled and between 583 and 976 ms with the processor slowed, and the drag rate never fell below 58 frames a second.

A single long frame shows up now and then: 116.7 ms in the 50-node drag with the processor slowed in this run, and between 33 and 83 ms at other sizes in the other runs. The harness records how long the slowest frame was, not which frame it was, so its cause is not known. It did not grow with the size of the graph: in this run the 100-node and 200-node drags had no frame longer than 33.4 ms.

## 4. Acceptance

| Measure | Pass when | Result | Verdict |
|---|---|---|---|
| Open 100 nodes and 150 edges | ≤ 2 s | 163 ms; 583 ms with the processor slowed 4× | Pass |
| Drag and pan at 100 nodes | ≥ 30 frames/s on the reference laptop profile | Drag 59 frames/s, pan 60 frames/s with the processor slowed 4× | Pass |
| Dragging one node | Re-renders only that node and its edges | In 39 pointer moves the dragged node rendered 39 times and no other node rendered at all; of 150 edges only the 3 that touch the node rendered | Pass |
| Keyboard: select, move, connect, delete | Possible without a pointer | The harness does all four, and undo, with key presses alone; `measure/recordings/keyboard.webm` shows it | Pass |
| Nested container rendering and child confinement | Works, including moving the parent | A child dragged far beyond its container stops at the container's edge; moving the container moves its children on screen exactly as far, and their positions inside it do not change | Pass |

Every target is met with a wide margin, so no mitigation is needed. The 200-node graph, twice the size of the requirement, opens in about one second with the processor slowed.

**What these results do not show.** They come from one machine and one browser engine, headless. The "mid-range laptop" is emulated by slowing the processor, which does not slow the graphics path. The cards are plain HTML; a card built from the component library will cost more per node. Nothing here was tried with a screen reader, on a touch device or in Firefox or Safari. A reviewer who wants certainty about the reference laptop should run `npm run measure` on one.

## 5. Patterns chosen for WP-6.15

### 5.1 Containers

- A container is an ordinary node of type `container` with a size in its `style`. A child is a node with `parentId` set to the container and `extent: 'parent'`. The child's `position` is relative to the container. The library does the confinement and moves the children with the parent; the editor writes no code for either.
- The parent comes before its children in the node array. Earlier versions of the library required that; the prototype keeps to it and did not test the opposite.
- Deleting a container deletes its children and every edge that touches any of them, as one undo step. The store does this; the harness does not exercise it.
- Automatic layout treats a container as one box. The children are laid out separately inside it.

### 5.2 Keyboard

The library's own keyboard support is switched off (`disableKeyboardA11y`, `deleteKeyCode={null}`), because it moves a node on a bare arrow key, and the editor needs the bare arrow keys for moving the focus. The canvas is one focusable element with the `application` role, and it handles keys itself:

| Keys | Action |
|---|---|
| Arrow keys | Move the focus to the nearest node in that direction. The focused node is the selected node |
| Alt + arrow | Move the focused node by 16 px; with Shift, by 64 px |
| C, then arrow keys, then Enter | Connect: C marks the focused node as the source, the arrow keys choose the target, Enter makes the edge, Escape cancels |
| Delete or Backspace | Delete the focused node |
| Control + D | Duplicate the focused node |
| Control + Z, Control + Shift + Z | Undo, redo |

Every action is announced in a live region (`role="status"`), including the case that nothing happened ("n1 and n2 are already connected."). "Nearest in that direction" is the node with the smallest distance along the direction, with a penalty for being off the axis; nodes that lie more across the direction than along it are not candidates.

### 5.3 Editor store

- One Zustand store holds the canvas document as the two arrays the library takes, `nodes` and `edges`, and is the single owner of them: the flow is controlled.
- A change keeps the identity of every node and edge it does not touch. This, and nothing else, is why dragging one node renders one node: the library compares identities.
- Components read the store through narrow selectors that return a primitive (`state.connectingFrom === id`), so a component renders again only when its own answer changes.
- `nodeTypes` and `edgeTypes` are declared once outside the component. A new object on every render makes the library rebuild every node.
- Undo and redo are stacks of patches (`move`, `add`, `remove`), not copies of the document. A patch is inverted to undo it. A whole drag is one patch: the store remembers where a node stood when its drag began and records the move when the drag ends.
- The store is the serialised form's owner too: the server's canvas format is produced from `nodes` and `edges`.

## 6. Library limitations that WP-6.15 must design around

1. **Version 13 changed the change-handling API.** `onNodesChange` receives a change set, not an array, and applies itself with `changes.applyTo(nodes)`; `applyNodeChanges` is no longer exported from the React package. Examples written for earlier versions do not compile.
2. **`extent: 'parent'` confines a child to the whole box of the parent**, header included. A child can be dragged over the container's title. The editor must either keep the header outside the area children can reach (a numeric `extent` instead of `'parent'`) or reserve the space with padding and a custom clamp.
3. **A container can only be grabbed where no child covers it.** With children in place, little of it is left. The container needs a drag handle on its header (`dragHandle`).
4. **The library's keyboard support and a focus-navigation model cannot both be on.** The editor owns the keyboard, as in section 5.2, and so also owns focus visibility and announcements.
5. **The render count above starts after the node is selected.** The harness resets the counters after the first pointer move of the drag, so whatever the selection itself renders was not counted. WP-6.15 should count it once, with the real cards.
6. **A dragged node renders once per pointer move, and so do the edges that touch it.** That is inherent: they are what moves. A node with many edges, or a very expensive card, is the case to watch; simplifying the card while it is dragged is the mitigation if it is ever needed. It was not needed here.

## 7. Reproducing the measurements

```
cd spikes/canvas
npm install
npx playwright install chromium
npm run build
npm run measure
```

The script prints the tables above, writes `measure/results.json` and `measure/recordings/keyboard.webm`, and exits with a non-zero code when an acceptance check fails. `npm run dev` opens the prototype for trying by hand; `?nodes=200` in the address sets the size.
