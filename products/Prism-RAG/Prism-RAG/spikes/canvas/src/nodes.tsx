import { BaseEdge, getBezierPath, Handle, Position, type EdgeProps, type NodeProps } from '@xyflow/react';
import { memo } from 'react';

import type { CardNode, ContainerNode } from './graph';
import { countEdgeRender, countNodeRender } from './metrics';
import { useCanvas } from './store';

/**
 * The card of a node: a title, three lines of settings and typed handles. It is what a node of the real
 * editor will cost to render, give or take.
 */
export const NodeCard = memo(function NodeCard({ id, data, selected }: NodeProps<CardNode>) {
  countNodeRender(id);
  // A narrow selector: this card renders again only when the answer for this one node changes.
  const isConnectSource = useCanvas((state) => state.connectingFrom === id);

  return (
    <div
      className={`card card--${data.kind}${selected ? ' card--selected' : ''}${isConnectSource ? ' card--connecting' : ''}`}
    >
      <Handle type="target" position={Position.Left} className="handle handle--message" />
      <div className="card__title">{data.title}</div>
      <ul className="card__settings">
        {data.settings.map((line) => (
          <li key={line}>{line}</li>
        ))}
      </ul>
      <Handle
        type="source"
        position={Position.Right}
        className={`handle handle--${data.kind === 'retrieval' ? 'chunks' : 'message'}`}
      />
    </div>
  );
});

/** A container: a node that other nodes live in, such as the body of a loop. Its children cannot leave it. */
export const ContainerCard = memo(function ContainerCard({ id, data, selected }: NodeProps<ContainerNode>) {
  countNodeRender(id);

  return (
    <div className={`container${selected ? ' container--selected' : ''}`}>
      <Handle type="target" position={Position.Left} className="handle handle--message" />
      <div className="container__title">{data.title}</div>
      <Handle type="source" position={Position.Right} className="handle handle--message" />
    </div>
  );
});

/** The default edge, with a render counter. */
export const CountingEdge = memo(function CountingEdge({
  id,
  sourceX,
  sourceY,
  targetX,
  targetY,
  sourcePosition,
  targetPosition,
  markerEnd,
}: EdgeProps) {
  countEdgeRender(id);
  const [path] = getBezierPath({ sourceX, sourceY, targetX, targetY, sourcePosition, targetPosition });

  return <BaseEdge id={id} path={path} markerEnd={markerEnd} />;
});
