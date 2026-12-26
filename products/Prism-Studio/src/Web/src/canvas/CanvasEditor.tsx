// The canvas editor (design 12, section 6.4; L10, section 6): the toolbar with the save state, undo, redo and Tidy; the palette; the canvas;
// the selected node's panel; and the bottom drawer with the checklist and the outline. The draft saves itself (sync/), keeps a copy on the
// device, resolves a conflict by the person's choice, and opens read-only when another person holds it or the window is narrower than
// 1024 px. An empty design offers its kind's templates and a starting node.
import { ReactFlowProvider, useReactFlow } from '@xyflow/react';
import { ArrowRedoRegular, ArrowUndoRegular, ChevronDownRegular, ChevronUpRegular, ErrorCircleRegular, FlowchartRegular, SparkleRegular } from '@fluentui/react-icons';
import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import type { GalleryTemplate, NodeDescriptor } from '@/api/pending';
import { announce } from '@/lib/announce';
import { useCommands } from '@/lib/commands';
import { breakpoints, useMinWidth } from '@/ui/media';
import { Badge, Button, Card, Caption1, Checkbox, makeStyles, MessageBar, MessageBarActions, MessageBarBody, MessageBarTitle, Tab, TabList, Text, tokens, Tooltip } from '@/ui/primitives';
import { FormDialog } from '@/ui/Dialogs';
import type { Status } from '@/ui/StatusBadge';
import { indexCatalogue, visualType } from './catalogue';
import { Checklist } from './Checklist';
import { ConfigPanel } from './ConfigPanel';
import type { CanvasDocument } from './document';
import { FlowCanvas, finitePosition } from './FlowCanvas';
import { tidy } from './layout/tidy';
import { Outline } from './Outline';
import { Palette } from './Palette';
import type { DesignOption } from './SchemaForm';
import { CanvasStoreContext, createCanvasStore, useCanvas, useCanvasStore, type CanvasStore } from './store';
import { changedNodes, DraftSync, mergeNodes, type SaveAnswer, type SyncState } from './sync/draftSync';
import { deviceCopy, type LocalCopy, type LocalDraft } from './sync/localCopy';
import { validate } from './validation/validate';

export interface CanvasEditorProps {
  document: CanvasDocument;
  baseHash: string;
  descriptors: readonly NodeDescriptor[];
  categories: readonly { id: string; name: string }[];
  capabilities: readonly string[];
  designs: readonly DesignOption[];
  /** Where the device's copy is kept: the workspace, solution and design. */
  storageKey: string;
  save: (document: CanvasDocument, baseHash: string) => Promise<SaveAnswer>;
  /** Another person holds the draft: it opens read-only with their name. */
  heldBy?: string | undefined;
  /** The person may look but not change (a viewer). */
  viewOnly?: boolean;
  templates?: readonly GalleryTemplate[];
  /** The header's title and actions, drawn by the page. */
  header: (state: { status: Status; label: string }) => ReactNode;
  local?: LocalCopy;
}

const useStyles = makeStyles({
  root: { display: 'grid', gridTemplateRows: 'auto auto 1fr auto', height: '100%', minHeight: 0 },
  toolbar: {
    display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, padding: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalM}`,
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`, flexWrap: 'wrap',
  },
  grow: { flexGrow: 1 },
  main: { display: 'grid', gridTemplateColumns: '260px 1fr auto', minHeight: 0 },
  palette: { borderRight: `1px solid ${tokens.colorNeutralStroke2}`, minHeight: 0 },
  panel: { width: '380px', borderLeft: `1px solid ${tokens.colorNeutralStroke2}`, minHeight: 0 },
  canvas: { position: 'relative', minHeight: 0 },
  empty: { position: 'absolute', inset: 0, display: 'grid', placeItems: 'center', zIndex: 5, pointerEvents: 'none' },
  emptyCard: { pointerEvents: 'auto', maxWidth: '560px', display: 'grid', gap: tokens.spacingVerticalM, padding: tokens.spacingHorizontalXL },
  templates: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  template: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalM, justifyContent: 'space-between' },
  drawer: { borderTop: `1px solid ${tokens.colorNeutralStroke2}`, display: 'grid', gridTemplateRows: 'auto 1fr', maxHeight: '40vh', minHeight: 0 },
  drawerHead: { display: 'flex', alignItems: 'center', paddingInline: tokens.spacingHorizontalS },
  drawerBody: { overflowY: 'auto', minHeight: 0 },
});

const statusOf: Record<SyncState['status'], Status> = { saved: 'saved', pending: 'unsaved', saving: 'saving', conflict: 'conflict', offline: 'offline', failed: 'failed' };

function Toolbar({ onTidy, checklistCount, onShowChecklist }: { onTidy: () => void; checklistCount: { errors: number; warnings: number }; onShowChecklist: () => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const { undo, redo } = useCanvas((s) => s);
  const canUndo = useCanvas((s) => s.past.length > 0 && s.readOnly === false);
  const canRedo = useCanvas((s) => s.future.length > 0 && s.readOnly === false);
  const readOnly = useCanvas((s) => s.readOnly);
  return (
    <div className={styles.toolbar} role="toolbar" aria-label={t('canvas.toolbar')}>
      <Tooltip content={t('canvas.undo')} relationship="label"><Button appearance="subtle" icon={<ArrowUndoRegular />} disabled={!canUndo} onClick={undo} /></Tooltip>
      <Tooltip content={t('canvas.redo')} relationship="label"><Button appearance="subtle" icon={<ArrowRedoRegular />} disabled={!canRedo} onClick={redo} /></Tooltip>
      <Button appearance="subtle" icon={<FlowchartRegular />} disabled={readOnly !== false} onClick={onTidy}>{t('canvas.tidy')}</Button>
      <span className={styles.grow} />
      <Button appearance="subtle" icon={<ErrorCircleRegular />} onClick={onShowChecklist}>
        {t('canvas.checklistCount', { errors: checklistCount.errors, warnings: checklistCount.warnings })}
      </Button>
    </div>
  );
}

function EmptyStart({ templates, onTemplate, onBlank }: { templates: readonly GalleryTemplate[]; onTemplate: (t: GalleryTemplate) => void; onBlank: () => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  return (
    <div className={styles.empty}>
      <Card className={styles.emptyCard}>
        <Text weight="semibold" size={400}>{t('design.startTitle')}</Text>
        <Text>{t('design.startIntro')}</Text>
        {templates.length > 0 && (
          <ul className={styles.templates} aria-label={t('design.templates')}>
            {templates.map((tpl) => (
              <li key={tpl.id} className={styles.template}>
                <span><Text weight="semibold">{tpl.name}</Text><Caption1 block>{tpl.description}</Caption1></span>
                <Button icon={<SparkleRegular />} onClick={() => onTemplate(tpl)} aria-label={t('design.useNamed', { name: tpl.name })}>{t('design.use')}</Button>
              </li>
            ))}
          </ul>
        )}
        <span><Button appearance="primary" onClick={onBlank}>{t('canvas.startBlank')}</Button></span>
      </Card>
    </div>
  );
}

function Editor(props: CanvasEditorProps & { store: CanvasStore }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const store = useCanvasStore();
  const flow = useReactFlow();
  const wide = useMinWidth(breakpoints.medium);
  const nodes = useCanvas((s) => s.nodes);
  const configOpen = useCanvas((s) => s.configOpen);
  const revision = useCanvas((s) => s.revision);
  const findings = useCanvas((s) => s.findings);
  const readOnly = useCanvas((s) => s.readOnly);
  const [sync, setSync] = useState<SyncState>({ status: 'saved', baseHash: props.baseHash, savedRevision: 0 });
  const [drawer, setDrawer] = useState<'checklist' | 'outline' | null>('checklist');
  const [restorable, setRestorable] = useState<LocalDraft | null>(null);
  const [choosing, setChoosing] = useState(false);
  const [mineFor, setMineFor] = useState<Set<string>>(new Set());
  const [connectFrom, setConnectFrom] = useState<string | null>(null);
  const syncRef = useRef<DraftSync | null>(null);
  const local = useMemo(() => props.local ?? deviceCopy(), [props.local]);
  const capabilities = useMemo(() => new Set(props.capabilities), [props.capabilities]);

  // Saving: one controller for the canvas's life.
  useEffect(() => {
    const controller = new DraftSync({ store, baseHash: props.baseHash, key: props.storageKey, save: props.save, local, onChange: setSync });
    syncRef.current = controller;
    void local.get(props.storageKey).then((copy) => { if (copy) setRestorable(copy); });
    const flushOnHide = () => void controller.flush();
    window.addEventListener('pagehide', flushOnHide);
    return () => { window.removeEventListener('pagehide', flushOnHide); controller.stop(); };
  // The controller is made once; a new draft remounts the editor.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [store]);

  // Read-only modes: another person holds the draft, or the window is narrow.
  useEffect(() => {
    store.getState().setReadOnly(props.viewOnly ? 'version' : props.heldBy ? 'locked' : !wide ? 'narrow' : false);
  }, [props.heldBy, props.viewOnly, store, wide]);

  // Passes 1 to 4 run on every change (L10, section 6.8).
  useEffect(() => {
    const s = store.getState();
    s.setFindings(validate(s.document(), { catalogue: s.catalogue, capabilities }));
  }, [revision, store, capabilities]);

  const add = (typeId: string): string | null => {
    const s = store.getState();
    const focused = s.nodes.find((n) => n.id === s.focused);
    const descriptor = s.catalogue.get(typeId);
    if (s.base.kind === 'agent' && descriptor?.role === 'attachment') return s.attach(typeId);
    const centre = flow.screenToFlowPosition({ x: window.innerWidth / 2, y: window.innerHeight / 2 });
    const at = finitePosition(focused ? { x: focused.position.x + 280, y: focused.position.y } : { x: Math.round(centre.x / 8) * 8, y: Math.round(centre.y / 8) * 8 }, s.nodes);
    const id = s.addNode(typeId, at);
    if (id) {
      if (focused && s.base.kind !== 'context') s.connect({ source: focused.id, target: id });
      s.select([id]);
      s.focus(id);
      announce(t('canvas.announce.added', { name: descriptor?.displayName ?? typeId }));
    }
    return id;
  };
  const doTidy = async () => {
    const s = store.getState();
    const positions = await tidy({
      nodes: s.nodes.map((n) => ({ id: n.id, width: n.measured?.width ?? 220, height: n.measured?.height ?? 100 })),
      edges: s.edges.map((e) => ({ source: e.source, target: e.target })),
    });
    store.getState().setPositions(positions);
    announce(t('canvas.announce.tidied'));
    void flow.fitView({ duration: 0 });
  };

  useCommands([
    { id: 'canvas-undo', title: t('canvas.undo'), shortcut: '$mod+z', group: 'screen', run: () => store.getState().undo() },
    { id: 'canvas-redo', title: t('canvas.redo'), shortcut: '$mod+Shift+z', group: 'screen', run: () => store.getState().redo() },
    { id: 'canvas-fit', title: t('canvas.fit'), shortcut: '0', group: 'screen', run: () => void flow.fitView({ duration: 0 }) },
    { id: 'canvas-tidy', title: t('canvas.tidy'), group: 'screen', when: () => store.getState().readOnly === false, run: () => void doTidy() },
    { id: 'canvas-outline', title: t('canvas.outline.title'), group: 'screen', run: () => setDrawer('outline') },
  ]);

  const counts = { errors: findings.filter((f) => f.severity === 'error').length, warnings: findings.filter((f) => f.severity === 'warning').length };
  const empty = nodes.length === 0 && readOnly === false;
  const anchor = [...store.getState().catalogue.values()].find((d) => d.typeId === 'begin' || visualType(d) === 'hub');
  const conflict = sync.status === 'conflict' && sync.theirs !== undefined;

  return (
    <div className={styles.root}>
      {props.header({ status: statusOf[sync.status], label: t(`canvas.sync.${sync.status}`) })}
      <div>
        {props.viewOnly && <MessageBar intent="info"><MessageBarBody>{t('canvas.viewOnly')}</MessageBarBody></MessageBar>}
        {!props.viewOnly && props.heldBy && <MessageBar intent="info"><MessageBarBody>{t('canvas.heldBy', { name: props.heldBy })}</MessageBarBody></MessageBar>}
        {!wide && <MessageBar intent="info"><MessageBarBody>{t('canvas.narrow')}</MessageBarBody></MessageBar>}
        {restorable && !conflict && (
          <MessageBar intent="warning" layout="multiline">
            <MessageBarBody>
              <MessageBarTitle>{restorable.baseHash === props.baseHash ? t('canvas.restore.title') : t('canvas.restore.olderTitle')}</MessageBarTitle>
              {restorable.baseHash === props.baseHash ? t('canvas.restore.body') : t('canvas.restore.olderBody')}
            </MessageBarBody>
            <MessageBarActions>
              <Button onClick={() => {
                // Restored as a change: it is saved against the server's draft, as "keep mine" would.
                store.getState().replaceDocument(restorable.document, 'restore');
                setRestorable(null);
              }}>{t('canvas.restore.restore')}</Button>
              <Button onClick={() => { void local.remove(props.storageKey); setRestorable(null); }}>{t('canvas.restore.discard')}</Button>
            </MessageBarActions>
          </MessageBar>
        )}
        {conflict && (
          <MessageBar intent="error" layout="multiline">
            <MessageBarBody><MessageBarTitle>{t('canvas.conflict.title')}</MessageBarTitle>{t('canvas.conflict.body')}</MessageBarBody>
            <MessageBarActions>
              <Button onClick={() => syncRef.current?.keepMine()}>{t('canvas.conflict.keepMine')}</Button>
              <Button onClick={() => {
                const mine = syncRef.current?.takeTheirs();
                if (mine) void navigator.clipboard?.writeText(mine);
                announce(t('canvas.conflict.tookTheirs'));
              }}>{t('canvas.conflict.takeTheirs')}</Button>
              <Button onClick={() => { setMineFor(new Set()); setChoosing(true); }}>{t('canvas.conflict.choose')}</Button>
            </MessageBarActions>
          </MessageBar>
        )}
      </div>
      <div className={styles.main} style={{ gridTemplateColumns: configOpen ? '260px 1fr 380px' : '260px 1fr' }}>
        <div className={styles.palette}><Palette categories={props.categories} onAdd={(typeId) => void add(typeId)} /></div>
        <div className={styles.canvas}>
          <Toolbar onTidy={() => void doTidy()} checklistCount={counts} onShowChecklist={() => setDrawer('checklist')} />
          <div style={{ position: 'absolute', inset: '41px 0 0 0' }}>
            <FlowCanvas onRequestConnect={(id) => { setConnectFrom(id); setDrawer('outline'); }} />
          </div>
          {empty && (
            <EmptyStart templates={props.templates ?? []}
              onTemplate={(tpl) => { store.getState().replaceDocument({ ...(tpl.document as unknown as CanvasDocument), kind: store.getState().base.kind }, 'template'); announce(t('design.applied', { name: tpl.name })); }}
              onBlank={() => { if (anchor) add(anchor.typeId); }} />
          )}
        </div>
        {configOpen && <div className={styles.panel}><ConfigPanel designs={props.designs} /></div>}
      </div>
      <section className={styles.drawer} aria-label={t('canvas.drawer')}>
        <div className={styles.drawerHead}>
          <TabList size="small" selectedValue={drawer ?? ''} onTabSelect={(_, d) => setDrawer(d.value as 'checklist' | 'outline')}>
            <Tab value="checklist">{t('canvas.checklist.title')} {counts.errors + counts.warnings > 0 && <Badge size="small" color={counts.errors > 0 ? 'danger' : 'warning'}>{counts.errors + counts.warnings}</Badge>}</Tab>
            <Tab value="outline">{t('canvas.outline.title')}</Tab>
          </TabList>
          <span className={styles.grow} />
          <Tooltip content={drawer ? t('canvas.hideDrawer') : t('canvas.showDrawer')} relationship="label">
            <Button appearance="subtle" icon={drawer ? <ChevronDownRegular /> : <ChevronUpRegular />} onClick={() => setDrawer(drawer ? null : 'checklist')} />
          </Tooltip>
        </div>
        {drawer && (
          <div className={styles.drawerBody}>
            {drawer === 'checklist' ? <Checklist savedHash={sync.baseHash} /> : <Outline key={connectFrom ?? ''} onAdd={add} initialConnect={connectFrom} />}
          </div>
        )}
      </section>
      <FormDialog open={choosing} title={t('canvas.conflict.chooseTitle')} submitLabel={t('canvas.conflict.merge')} onClose={() => setChoosing(false)}
        onSubmit={async () => {
          if (!sync.theirs) return;
          syncRef.current?.merge(mergeNodes(store.getState().document(), sync.theirs.document, mineFor));
        }}>
        <Text>{t('canvas.conflict.chooseIntro')}</Text>
        {sync.theirs && changedNodes(store.getState().document(), sync.theirs.document).map((c) => (
          <Checkbox key={c.id} label={t('canvas.conflict.keepMineFor', { name: c.mine?.name ?? c.theirs?.name ?? c.id })} checked={mineFor.has(c.id)}
            onChange={(_, d) => setMineFor((s) => { const n = new Set(s); if (d.checked === true) n.add(c.id); else n.delete(c.id); return n; })} />
        ))}
      </FormDialog>
    </div>
  );
}

export function CanvasEditor(props: CanvasEditorProps) {
  const [store] = useState(() => createCanvasStore(props.document, indexCatalogue(props.descriptors)));
  useEffect(() => { store.getState().setCatalogue(indexCatalogue(props.descriptors)); }, [props.descriptors, store]);
  return (
    <CanvasStoreContext.Provider value={store}>
      <ReactFlowProvider>
        <Editor {...props} store={store} />
      </ReactFlowProvider>
    </CanvasStoreContext.Provider>
  );
}
