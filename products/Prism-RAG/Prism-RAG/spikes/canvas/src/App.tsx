import { Background, Controls, MiniMap, ReactFlow, type EdgeTypes, type NodeTypes } from '@xyflow/react';
import '@xyflow/react/style.css';
import { useEffect } from 'react';

import './canvas.css';
import { generateGraph } from './graph';
import { handleCanvasKey } from './keyboard';
import { layout } from './layout';
import { ContainerCard, CountingEdge, NodeCard } from './nodes';
import { useCanvas } from './store';

// Declared once, outside the component: a new object on every render would make the library rebuild every node.
const nodeTypes: NodeTypes = { card: NodeCard, container: ContainerCard };
const edgeTypes: EdgeTypes = { counting: CountingEdge };

function sizeFromUrl(): { nodeCount: number; edgeCount: number } {
  const parameters = new URLSearchParams(window.location.search);
  const nodeCount = Number(parameters.get('nodes') ?? 100);
  return { nodeCount, edgeCount: Number(parameters.get('edges') ?? Math.round(nodeCount * 1.5)) };
}

export function App() {
  const nodes = useCanvas((state) => state.nodes);
  const edges = useCanvas((state) => state.edges);
  const onNodesChange = useCanvas((state) => state.onNodesChange);
  const onEdgesChange = useCanvas((state) => state.onEdgesChange);
  const connect = useCanvas((state) => state.connect);
  const focus = useCanvas((state) => state.focus);
  const announcement = useCanvas((state) => state.announcement);
  const connecting = useCanvas((state) => state.connectingFrom !== null);

  useEffect(() => {
    const { nodeCount, edgeCount } = sizeFromUrl();
    const graph = generateGraph(nodeCount, edgeCount);
    useCanvas.getState().load(layout(graph.nodes, graph.edges), graph.edges);
    window.__canvas = useCanvas;
  }, []);

  return (
    <div
      className="canvas"
      role="application"
      aria-label="Workflow canvas"
      tabIndex={0}
      onKeyDown={handleCanvasKey}
      data-testid="canvas"
    >
      <ReactFlow
        nodes={nodes}
        edges={edges}
        nodeTypes={nodeTypes}
        edgeTypes={edgeTypes}
        onNodesChange={onNodesChange}
        onEdgesChange={onEdgesChange}
        onConnect={connect}
        onNodeClick={(_event, node) => focus(node.id)}
        onInit={() => {
          // Two frames after the library reports that it is ready, the nodes are measured and painted.
          requestAnimationFrame(() => requestAnimationFrame(() => (window.__canvasReady = performance.now())));
        }}
        fitView
        minZoom={0.05}
        // The prototype has its own keyboard model; the library's would move a node on a bare arrow key.
        disableKeyboardA11y
        deleteKeyCode={null}
      >
        <Background />
        <Controls />
        <MiniMap pannable zoomable />
      </ReactFlow>
      <div
        className={`status${connecting ? ' status--connecting' : ''}`}
        role="status"
        aria-live="polite"
        data-testid="status"
      >
        {announcement}
      </div>
    </div>
  );
}
