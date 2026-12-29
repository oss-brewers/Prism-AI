// A run on the canvas of the version it ran (design 12, section 6.8): read-only, with each node's outcome, time and cost from the run's
// trace (L09, section 3.3). Choosing a node opens its record in the panel beside it.
import { ReactFlowProvider } from '@xyflow/react';
import { useEffect, useState } from 'react';
import type { NodeDescriptor, Trace } from '@/api/pending';
import type { NodeRunState } from '@/lib/runState';
import { indexCatalogue } from './catalogue';
import type { CanvasDocument } from './document';
import { FlowCanvas } from './FlowCanvas';
import { NodeRun } from './NodeRun';
import { CanvasStoreContext, createCanvasStore, useCanvas } from './store';

const statusOf = (s: string): NodeRunState['status'] => (s === 'failed' ? 'failed' : s === 'completed' || s === 'succeeded' ? 'succeeded' : 'running');

/** The overlay from a trace: for each node its last activation's outcome and port, and its activations' time and cost summed. */
export function overlayOf(trace: Trace | undefined): Record<string, NodeRunState> {
  const out: Record<string, NodeRunState> = {};
  (trace?.nodes ?? []).forEach((n, i) => {
    const last = n.activations.at(-1);
    if (!last) return;
    const costs = n.activations.map((a) => (a.usage?.cost !== undefined ? Number(a.usage.cost) : undefined)).filter((c): c is number => c !== undefined && Number.isFinite(c));
    const state: NodeRunState = {
      status: statusOf(last.status), order: i + 1, activations: n.activations.length,
      durationMs: n.activations.reduce((sum, a) => sum + (a.durationMs ?? 0), 0),
    };
    if (last.port) state.port = last.port;
    if (costs.length > 0) state.usage = { inputTokens: 0, outputTokens: 0, cost: costs.reduce((a, b) => a + b, 0), ...(n.activations.find((a) => a.usage?.currency)?.usage?.currency ? { currency: n.activations.find((a) => a.usage?.currency)!.usage!.currency! } : {}) };
    if (last.input !== undefined) state.input = last.input;
    if (last.output !== undefined) state.output = last.output;
    out[n.nodeId] = state;
  });
  return out;
}

function Panel() {
  const open = useCanvas((s) => s.configOpen);
  return open ? <div style={{ width: 340, overflowY: 'auto', padding: 12, borderLeft: '1px solid var(--colorNeutralStroke2)' }}><NodeRun id={open} /></div> : null;
}

export function RunCanvas({ document, descriptors, trace }: { document: CanvasDocument; descriptors: readonly NodeDescriptor[]; trace: Trace | undefined }) {
  const [store] = useState(() => {
    const s = createCanvasStore(document, indexCatalogue(descriptors));
    s.getState().setReadOnly('version');
    return s;
  });
  useEffect(() => { store.getState().setOverlay(overlayOf(trace)); }, [store, trace]);
  return (
    <CanvasStoreContext.Provider value={store}>
      <ReactFlowProvider>
        <div style={{ display: 'flex', height: '100%', minHeight: 420 }}>
          <div style={{ position: 'relative', flexGrow: 1 }}>
            <div style={{ position: 'absolute', inset: 0 }}><FlowCanvas onRequestConnect={() => undefined} /></div>
          </div>
          <Panel />
        </div>
      </ReactFlowProvider>
    </CanvasStoreContext.Provider>
  );
}
