// A container's body on a canvas of its own (design 12, section 6.4; design 03, section 6): a loop's steps are edited where they are drawn,
// with the palette and the panel, in a wide dialog over the design. The body is written back to its container as one undoable change when
// the dialog closes; its steps' positions are kept in the body's own layout. Validation of the body runs with the design's, which walks
// every body.
import { ReactFlowProvider } from '@xyflow/react';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { WideDialog } from '@/ui/Dialogs';
import { makeStyles, tokens } from '@/ui/primitives';
import { ConfigPanel } from './ConfigPanel';
import type { CanvasDocument, LayoutEntry } from './document';
import { FlowCanvas } from './FlowCanvas';
import { Palette } from './Palette';
import type { DesignOption } from './SchemaForm';
import { CanvasStoreContext, createCanvasStore, useCanvas, useCanvasStore } from './store';

const useStyles = makeStyles({
  grid: { display: 'grid', gridTemplateColumns: '240px 1fr auto', height: '65vh', minHeight: 0, border: `1px solid ${tokens.colorNeutralStroke2}` },
  palette: { borderRight: `1px solid ${tokens.colorNeutralStroke2}`, minHeight: 0, overflowY: 'auto' },
  surface: { position: 'relative', minHeight: 0 },
  panel: { width: '340px', borderLeft: `1px solid ${tokens.colorNeutralStroke2}`, minHeight: 0 },
});

type Body = NonNullable<CanvasDocument['nodes'][number]['body']> & { layout?: Record<string, LayoutEntry> };

function Inner({ categories, designs }: { categories: readonly { id: string; name: string }[]; designs: readonly DesignOption[] }) {
  const styles = useStyles();
  const store = useCanvasStore();
  const open = useCanvas((s) => s.configOpen);
  const add = (typeId: string) => {
    const s = store.getState();
    const at = { x: 40 + (s.nodes.length % 4) * 280, y: 40 + Math.floor(s.nodes.length / 4) * 160 };
    const id = s.addNode(typeId, at);
    if (id) { s.select([id]); s.focus(id); }
  };
  return (
    <div className={styles.grid} style={{ gridTemplateColumns: open ? '240px 1fr 340px' : '240px 1fr' }}>
      <div className={styles.palette}><Palette categories={categories} onAdd={add} /></div>
      <div className={styles.surface}><div style={{ position: 'absolute', inset: 0 }}><FlowCanvas onRequestConnect={() => undefined} /></div></div>
      {open && <div className={styles.panel}><ConfigPanel designs={designs} /></div>}
    </div>
  );
}

export function BodyEditor({ id, categories, designs, onClose }: { id: string; categories: readonly { id: string; name: string }[]; designs: readonly DesignOption[]; onClose: () => void }) {
  const { t } = useTranslation();
  const parent = useCanvasStore();
  const container = parent.getState().nodes.find((n) => n.id === id)?.data.node;
  const [store] = useState(() => {
    const p = parent.getState();
    const body = (container?.body ?? { nodes: [], edges: [] }) as Body;
    const nested = createCanvasStore({ ...p.document(), nodes: body.nodes, edges: body.edges, layout: body.layout ?? {} }, p.catalogue);
    nested.getState().setReadOnly(p.readOnly);
    return nested;
  });
  const close = () => {
    const s = store.getState();
    if (s.past.length > 0 && parent.getState().readOnly === false) {
      const doc = s.document();
      const before = (container?.body ?? {}) as Body;
      parent.getState().updateBody(id, { ...before, nodes: doc.nodes, edges: doc.edges, layout: doc.layout ?? {} });
    }
    onClose();
  };
  return (
    <WideDialog open title={t('canvas.body.title', { name: container?.name ?? id })} onClose={close}>
      <CanvasStoreContext.Provider value={store}>
        <ReactFlowProvider>
          <Inner categories={categories} designs={designs} />
        </ReactFlowProvider>
      </CanvasStoreContext.Provider>
    </WideDialog>
  );
}
