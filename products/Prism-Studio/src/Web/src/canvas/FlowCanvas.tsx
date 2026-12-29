// The canvas (design 12, sections 5.7 and 6.4; L10, section 7). React Flow draws the store's nodes and edges; the store's commands make every
// change. A palette entry dropped on empty space adds a step there, on an edge inserts it into the edge, on an agent canvas attaches to the
// agent. Connections are checked as they are drawn; marquee and Shift-click select; positions snap to 8 px; Alt-drag duplicates; a node's
// context menu offers its actions; copy and paste carry nodes as JSON. With focus on the canvas, the arrows move between nodes in reading
// order, Shift+arrows move the focused node (Ctrl too: by 1 px), Enter opens its settings and Delete removes it.
import '@xyflow/react/dist/style.css';
import {
  Background, Controls, MiniMap, ReactFlow, SelectionMode, useReactFlow, type Connection, type IsValidConnection, type NodeChangeset, type OnSelectionChangeParams,
} from '@xyflow/react';
import { useCallback, useRef, type DragEvent, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { announce } from '@/lib/announce';
import { makeStyles, tokens } from '@/ui/primitives';
import { attachmentPort } from './catalogue';
import { nodeTypes } from './NodeCard';
import { nodeTypeFormat, rememberType } from './Palette';
import type { LinkEdge, StepNode } from './serializer';
import { copyFormat, useCanvas, useCanvasStore } from './store';

const useStyles = makeStyles({
  root: { position: 'relative', height: '100%', minHeight: 0, outlineStyle: 'none', ':focus-visible': { boxShadow: `inset 0 0 0 2px ${tokens.colorStrokeFocus2}` } },
});

const grid: [number, number] = [8, 8];

/** A position the view can draw: a canvas not yet laid out gives no finite coordinates, and then the step goes beside the others. */
export function finitePosition(point: { x: number; y: number }, nodes: readonly StepNode[]): { x: number; y: number } {
  if (Number.isFinite(point.x) && Number.isFinite(point.y)) return point;
  const right = nodes.reduce((m, n) => Math.max(m, n.position.x), -280);
  return { x: right + 280, y: 0 };
}

/** The edge whose middle is nearest a point, within 48 px of it: where a dropped step would be inserted. */
export function edgeAt(point: { x: number; y: number }, nodes: readonly StepNode[], edges: readonly LinkEdge[]): LinkEdge | undefined {
  const centre = (id: string) => {
    const n = nodes.find((x) => x.id === id);
    return n ? { x: n.position.x + (n.measured?.width ?? 200) / 2, y: n.position.y + (n.measured?.height ?? 80) / 2 } : null;
  };
  let best: { edge: LinkEdge; distance: number } | undefined;
  for (const e of edges) {
    const a = centre(e.source);
    const b = centre(e.target);
    if (!a || !b) continue;
    const mid = { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 };
    const distance = Math.hypot(mid.x - point.x, mid.y - point.y);
    if (distance <= 48 && (!best || distance < best.distance)) best = { edge: e, distance };
  }
  return best?.edge;
}

/** The node nearest the focused one in a direction, by position: reading order for the arrows. */
function nextNode(nodes: readonly StepNode[], from: StepNode | undefined, key: string): StepNode | undefined {
  if (nodes.length === 0) return undefined;
  if (!from) return [...nodes].sort((a, b) => a.position.y - b.position.y || a.position.x - b.position.x)[0];
  const dir = { ArrowRight: [1, 0], ArrowLeft: [-1, 0], ArrowDown: [0, 1], ArrowUp: [0, -1] }[key] as [number, number];
  let best: { node: StepNode; score: number } | undefined;
  for (const n of nodes) {
    if (n.id === from.id) continue;
    const dx = n.position.x - from.position.x;
    const dy = n.position.y - from.position.y;
    const along = dx * dir[0] + dy * dir[1];
    if (along <= 0) continue;
    const across = Math.abs(dx * dir[1]) + Math.abs(dy * dir[0]);
    const score = along + across * 2;
    if (!best || score < best.score) best = { node: n, score };
  }
  return best?.node;
}

export function FlowCanvas({ onRequestConnect }: { onRequestConnect: (nodeId: string) => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const store = useCanvasStore();
  const flow = useReactFlow();
  const nodes = useCanvas((s) => s.nodes);
  const edges = useCanvas((s) => s.edges);
  const selection = useCanvas((s) => s.selection);
  const readOnly = useCanvas((s) => s.readOnly);
  const kind = useCanvas((s) => s.base.kind);
  const dragStart = useRef<Record<string, { x: number; y: number }> | null>(null);
  const wrapper = useRef<HTMLDivElement>(null);
  const shown = nodes.map((n) => (selection.has(n.id) ? { ...n, selected: true } : n.selected ? { ...n, selected: false } : n));
  const nameOf = (id: string) => nodes.find((n) => n.id === id)?.data.node.name ?? id;

  const onNodesChange = useCallback((changes: NodeChangeset<StepNode>) => {
    const s = store.getState();
    const moves: Record<string, { x: number; y: number }> = {};
    for (const c of changes) {
      if (c.type === 'position' && c.position) moves[c.id] = c.position;
      if (c.type === 'dimensions' && c.dimensions) {
        // Measured sizes are the view's, not the document's: kept without a patch.
        const { width, height } = c.dimensions;
        const current = store.getState().nodes.find((n) => n.id === c.id);
        if (current && (current.measured?.width !== width || current.measured?.height !== height)) {
          store.setState({ nodes: store.getState().nodes.map((n) => (n.id === c.id ? { ...n, measured: { width, height } } : n)) });
        }
      }
      if (c.type === 'remove') s.removeNodes([c.id]);
    }
    if (Object.keys(moves).length > 0) s.setPositions(moves, `drag:${Object.keys(moves).sort().join(',')}`);
  }, [store]);

  const isValidConnection: IsValidConnection = useCallback((c) => store.getState().check({ source: c.source, sourcePort: c.sourceHandle ?? null, target: c.target }).ok, [store]);
  const onConnect = useCallback((c: Connection) => {
    const v = store.getState().connect({ source: c.source, sourcePort: c.sourceHandle, target: c.target });
    announce(v.ok ? t('canvas.announce.connected', { from: nameOf(c.source), to: nameOf(c.target) }) : t(v.reason));
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [store, t, nodes]);

  const onDrop = (event: DragEvent<HTMLDivElement>) => {
    const typeId = event.dataTransfer.getData(nodeTypeFormat);
    const s = store.getState();
    if (!typeId || s.readOnly !== false) {
      const text = event.dataTransfer.getData('text/plain');
      if (text.includes('"nodes"')) {
        event.preventDefault();
        s.paste(text, flow.screenToFlowPosition({ x: event.clientX, y: event.clientY }));
      }
      return;
    }
    event.preventDefault();
    const at = flow.screenToFlowPosition({ x: event.clientX, y: event.clientY });
    const snapped = { x: Math.round(at.x / 8) * 8, y: Math.round(at.y / 8) * 8 };
    const position = finitePosition(snapped, s.nodes);
    const descriptor = s.catalogue.get(typeId);
    let id: string | null;
    if (kind === 'agent' && attachmentPort(descriptor) !== undefined) id = s.attach(typeId, position);
    else {
      const edge = edgeAt(at, s.nodes, s.edges);
      id = edge ? s.insertOnEdge(typeId, edge.id, position) : s.addNode(typeId, position);
    }
    if (id) {
      rememberType(typeId);
      s.select([id]);
      s.focus(id);
      announce(t('canvas.announce.added', { name: descriptor?.displayName ?? typeId }));
    }
  };

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    if ((event.target as HTMLElement).closest('input,textarea,select')) return;
    const s = store.getState();
    const focused = s.nodes.find((n) => n.id === s.focused);
    if (event.key.startsWith('Arrow')) {
      event.preventDefault();
      if (event.shiftKey && focused && s.readOnly === false) {
        const step = event.ctrlKey || event.metaKey ? 1 : 8;
        const d = { ArrowRight: [step, 0], ArrowLeft: [-step, 0], ArrowDown: [0, step], ArrowUp: [0, -step] }[event.key] as [number, number];
        s.moveBy([focused.id], d[0], d[1]);
        return;
      }
      const target = nextNode(s.nodes, focused, event.key);
      if (target) {
        s.focus(target.id);
        s.select([target.id]);
        announce(target.data.node.name ?? target.id);
      }
      return;
    }
    if (event.key === 'Enter' && focused) { event.preventDefault(); s.openConfig(focused.id); return; }
    if ((event.key === 'Delete' || event.key === 'Backspace') && s.selection.size > 0 && s.readOnly === false) {
      event.preventDefault();
      const names = [...s.selection].map(nameOf).join(', ');
      s.removeNodes([...s.selection]);
      announce(t('canvas.announce.removed', { name: names }));
      return;
    }
    if (event.key.toLowerCase() === 'c' && !event.ctrlKey && !event.metaKey && focused) { event.preventDefault(); onRequestConnect(focused.id); }
  };

  return (
    <div ref={wrapper} className={styles.root} tabIndex={0} onKeyDown={onKeyDown} aria-label={t('canvas.surface')} role="application"
      onCopy={(e) => { const s = store.getState(); if (s.selection.size === 0) return; e.preventDefault(); const text = s.copy([...s.selection]); e.clipboardData.setData('text/plain', text); e.clipboardData.setData(copyFormat, text); }}
      onPaste={(e) => {
        const text = e.clipboardData.getData(copyFormat) || e.clipboardData.getData('text/plain');
        if (!text.includes('"nodes"')) return;
        e.preventDefault();
        const ids = store.getState().paste(text);
        if (ids.length > 0) announce(t('canvas.announce.pasted', { count: ids.length }));
      }}
      onDragOver={(e) => { if (Array.from(e.dataTransfer.types).includes(nodeTypeFormat)) { e.preventDefault(); e.dataTransfer.dropEffect = 'copy'; } }}
      onDrop={onDrop}>
      <ReactFlow<StepNode, LinkEdge>
        nodes={shown}
        edges={edges}
        nodeTypes={nodeTypes}
        onNodesChange={onNodesChange}
        onConnect={onConnect}
        isValidConnection={isValidConnection}
        onSelectionChange={({ nodes: picked }: OnSelectionChangeParams<StepNode, LinkEdge>) => {
          const ids = picked.map((n) => n.id).sort();
          const current = [...store.getState().selection].sort();
          if (ids.join() !== current.join()) store.getState().select(ids);
        }}
        onNodeClick={(_, n) => { store.getState().focus(n.id); }}
        onNodeDoubleClick={(_, n) => store.getState().requestRename(n.id)}
        onNodeDragStart={(e, _n, dragged) => {
          // Alt-drag duplicates: the copies are left where the originals were.
          dragStart.current = e.altKey ? Object.fromEntries(dragged.map((d) => [d.id, { ...d.position }])) : null;
        }}
        onNodeDragStop={() => {
          const originals = dragStart.current;
          dragStart.current = null;
          if (!originals) return;
          const s = store.getState();
          s.paste(s.copy(Object.keys(originals)), Object.values(originals)[0]);
        }}
        onEdgesDelete={(gone) => store.getState().removeEdges(gone.map((e) => e.id))}
        nodesDraggable={readOnly === false}
        nodesConnectable={readOnly === false}
        elementsSelectable
        selectionOnDrag
        selectionMode={SelectionMode.Partial}
        panOnDrag={[1, 2]}
        snapToGrid
        snapGrid={grid}
        deleteKeyCode={null}
        onInit={(instance) => {
          // Fit only a canvas that has a size: fitting an unmeasured one gives a zoom that is not a number.
          if ((wrapper.current?.clientWidth ?? 0) > 0) void instance.fitView();
        }}
        onlyRenderVisibleElements={nodes.length > 100}
        proOptions={{ hideAttribution: true }}
      >
        <Background gap={16} />
        <Controls showInteractive={false} />
        <MiniMap pannable zoomable ariaLabel={t('canvas.minimap')} />
      </ReactFlow>
    </div>
  );
}
