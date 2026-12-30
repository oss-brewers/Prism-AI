// The canvas editor (design 12, section 6.4; L10, section 6): the toolbar with the save state, undo, redo and Tidy; the palette; the canvas;
// the selected node's panel; and the bottom drawer with the checklist and the outline. The draft saves itself (sync/), keeps a copy on the
// device, resolves a conflict by the person's choice, and opens read-only when another person holds it or the window is narrower than
// 1024 px. An empty design offers its kind's templates and a starting node. With the page's service it also tests the saved draft (the
// test pane, the timeline and the overlay; the draft read-only while its test runs), lists the versions with their difference, and
// publishes. A team chooses its pattern first; the kinds' layouts and the budget bar come from the catalogue's hints.
import { ReactFlowProvider, useReactFlow } from '@xyflow/react';
import { ArrowRedoRegular, ArrowUndoRegular, ChevronDownRegular, ChevronUpRegular, CloudArrowUpRegular, ErrorCircleRegular, FlowchartRegular, PlayRegular, SparkleRegular } from '@fluentui/react-icons';
import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import type { GalleryTemplate, ModelEntry, NodeDescriptor, Publication } from '@/api/pending';
import { openStream } from '@/api/sse';
import { announce } from '@/lib/announce';
import { useCommands } from '@/lib/commands';
import { isActive } from '@/lib/runState';
import { breakpoints, useMinWidth } from '@/ui/media';
import { Badge, Button, Card, Caption1, Checkbox, makeStyles, MessageBar, MessageBarActions, MessageBarBody, MessageBarTitle, Tab, TabList, Text, tokens, Tooltip } from '@/ui/primitives';
import { FormDialog } from '@/ui/Dialogs';
import type { Status } from '@/ui/StatusBadge';
import { indexCatalogue, visualType } from './catalogue';
import { CanvasSearch } from './CanvasSearch';
import { Checklist } from './Checklist';
import { ConfigPanel } from './ConfigPanel';
import type { CanvasDocument } from './document';
import { estimateNodes } from './estimates';
import { FlowCanvas, finitePosition } from './FlowCanvas';
import { kindLayout } from './layout/kinds';
import { tidy } from './layout/tidy';
import { KindBar, PatternChooser } from './KindBar';
import { Outline } from './Outline';
import { Palette } from './Palette';
import { PublishDialog } from './PublishDialog';
import { ActivateDialog, SamplePane } from './ContextPanes';
import { DraftQuestion } from './DraftQuestion';
import { RetrievalTry } from './RetrievalTry';
import type { DesignOption } from './SchemaForm';
import { DesignServiceContext, type DesignService } from './services';
import { CanvasStoreContext, createCanvasStore, useCanvas, useCanvasStore, type CanvasStore } from './store';
import { changedNodes, DraftSync, mergeNodes, type SaveAnswer, type SyncState } from './sync/draftSync';
import { deviceCopy, type LocalCopy, type LocalDraft } from './sync/localCopy';
import { TestPane, Timeline } from './TestPane';
import { useRunStream } from '@/lib/useRunStream';
import { validate } from './validation/validate';
import { DraftHistory, VersionsPanel } from './VersionsPanel';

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
  /** Test runs, versions and publication; without it the editor offers none of them. */
  service?: DesignService;
  /** The workspace's models with their prices, for the estimates on nodes. */
  models?: readonly ModelEntry[] | undefined;
  onPublished?: (publication: Publication) => void;
  /** For a context layer, the version whose templates are current. */
  activeVersion?: number | undefined;
  /** The person holding the draft gave it back: the page may take the lock now. */
  onUnlocked?: () => void;
}

type Drawer = 'checklist' | 'test' | 'run' | 'versions' | 'history' | 'outline' | 'sample' | 'question' | 'retrieve';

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
  // A column, not a grid of three rows: the kind's bar is often absent, and a grid would then place the canvas in its empty row.
  canvas: { display: 'flex', flexDirection: 'column', minHeight: 0 },
  surface: { position: 'relative', minHeight: 0, flexGrow: 1, flexBasis: 0 },
  empty: { position: 'absolute', inset: 0, display: 'grid', placeItems: 'center', zIndex: 5, pointerEvents: 'none' },
  emptyCard: { pointerEvents: 'auto', maxWidth: '560px', display: 'grid', gap: tokens.spacingVerticalM, padding: tokens.spacingHorizontalXL },
  templates: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  template: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalM, justifyContent: 'space-between' },
  drawer: { borderTop: `1px solid ${tokens.colorNeutralStroke2}`, display: 'grid', gridTemplateRows: 'auto 1fr', maxHeight: '40vh', minHeight: 0 },
  drawerHead: { display: 'flex', alignItems: 'center', paddingInline: tokens.spacingHorizontalS },
  drawerBody: { overflowY: 'auto', minHeight: 0 },
});

const statusOf: Record<SyncState['status'], Status> = { saved: 'saved', pending: 'unsaved', saving: 'saving', conflict: 'conflict', offline: 'offline', failed: 'failed' };

interface ToolbarProps {
  onTidy: () => void;
  checklistCount: { errors: number; warnings: number };
  onShowChecklist: () => void;
  onTest?: (() => void) | undefined;
  onPublish?: (() => void) | undefined;
  onActivate?: (() => void) | undefined;
  canPublish: boolean;
  searching: boolean;
  onSearching: (open: boolean) => void;
}

function Toolbar({ onTidy, checklistCount, onShowChecklist, onTest, onPublish, onActivate, canPublish, searching, onSearching }: ToolbarProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const { undo, redo } = useCanvasStore().getState();
  const canUndo = useCanvas((s) => s.past.length > 0 && s.readOnly === false);
  const canRedo = useCanvas((s) => s.future.length > 0 && s.readOnly === false);
  const readOnly = useCanvas((s) => s.readOnly);
  return (
    <div className={styles.toolbar} role="toolbar" aria-label={t('canvas.toolbar')}>
      <Tooltip content={t('canvas.undo')} relationship="label"><Button appearance="subtle" icon={<ArrowUndoRegular />} disabled={!canUndo} onClick={undo} /></Tooltip>
      <Tooltip content={t('canvas.redo')} relationship="label"><Button appearance="subtle" icon={<ArrowRedoRegular />} disabled={!canRedo} onClick={redo} /></Tooltip>
      <Button appearance="subtle" icon={<FlowchartRegular />} disabled={readOnly !== false} onClick={onTidy}>{t('canvas.tidy')}</Button>
      <CanvasSearch open={searching} onOpenChange={onSearching} />
      <span className={styles.grow} />
      <Button appearance="subtle" icon={<ErrorCircleRegular />} onClick={onShowChecklist}>
        {t('canvas.checklistCount', { errors: checklistCount.errors, warnings: checklistCount.warnings })}
      </Button>
      {onTest && <Button appearance="subtle" icon={<PlayRegular />} onClick={onTest}>{t('test.test')}</Button>}
      {onActivate && <Button appearance="subtle" onClick={onActivate}>{t('contextCanvas.activate.action')}</Button>}
      {onPublish && <Button appearance="primary" icon={<CloudArrowUpRegular />} disabled={!canPublish} onClick={onPublish}>{t('publish.publish')}</Button>}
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
  // The count, not the nodes: the editor does not draw again on every drag step.
  const nodeCount = useCanvas((s) => s.nodes.length);
  const configOpen = useCanvas((s) => s.configOpen);
  const revision = useCanvas((s) => s.contentRevision);
  const findings = useCanvas((s) => s.findings);
  const readOnly = useCanvas((s) => s.readOnly);
  const [sync, setSync] = useState<SyncState>({ status: 'saved', baseHash: props.baseHash, savedRevision: 0 });
  const [drawer, setDrawer] = useState<Drawer | null>('checklist');
  const [publishing, setPublishing] = useState(false);
  const [activating, setActivating] = useState(false);
  const [searching, setSearching] = useState(false);
  const run = useRunStream(props.service?.resume);
  const running = isActive(run.state);
  const [restorable, setRestorable] = useState<LocalDraft | null>(null);
  const [choosing, setChoosing] = useState(false);
  const [mineFor, setMineFor] = useState<Set<string>>(new Set());
  const [connectFrom, setConnectFrom] = useState<string | null>(null);
  // A context layer's pinned question: it stays while the drawer's tabs change, to be asked again after each change.
  const [question, setQuestion] = useState('');
  const [compare, setCompare] = useState('');
  const syncRef = useRef<DraftSync | null>(null);
  const onUnlocked = useRef(props.onUnlocked);
  useEffect(() => { onUnlocked.current = props.onUnlocked; }, [props.onUnlocked]);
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

  // Read-only modes: another person holds the draft, the window is narrow, or the draft's test is running.
  useEffect(() => {
    store.getState().setReadOnly(props.viewOnly ? 'version' : props.heldBy ? 'locked' : !wide ? 'narrow' : running ? 'running' : false);
  }, [props.heldBy, props.viewOnly, store, wide, running]);

  // A canvas open read-only (another person holds the draft, or the person only views it) follows the saves live (design 12, section 6.4): each
  // save the draft's events announce is read and shown, and the holder giving the lock back lets the page take it.
  const following = props.service !== undefined && (props.viewOnly === true || props.heldBy !== undefined);
  useEffect(() => {
    const service = props.service;
    if (!following || !service) return undefined;
    let live = true;
    const stream = openStream<{ documentHash?: string } | undefined>(() => service.draftEvents(), {
      onEvent: (e) => {
        if (e.event === 'draft.unlocked') onUnlocked.current?.();
        if (e.event !== 'draft.saved' || (e.data?.documentHash !== undefined && e.data.documentHash === syncRef.current?.current.baseHash)) return;
        void service.currentDraft().then((current) => {
          if (live && syncRef.current?.follow(current.document, current.documentHash)) announce(t('canvas.followed'));
        }, () => undefined);
      },
    }, { endsOn: () => false });
    return () => { live = false; stream.close(); };
  }, [following, props.service, t]);

  // After an accepted save the server's passes run on the saved draft (L10, section 6.8); the checklist shows them for that hash.
  useEffect(() => {
    if (!props.service || sync.status !== 'saved' || sync.savedRevision === 0) return undefined;
    let live = true;
    props.service.validate(sync.baseHash).then(
      (r) => { if (live) store.getState().setServerFindings({ forHash: r.forHash, items: r.findings }); },
      () => undefined,
    );
    return () => { live = false; };
  }, [props.service, sync.status, sync.baseHash, sync.savedRevision, store]);

  // The overlay follows the test run; the estimates follow the document and the models' prices.
  useEffect(() => { store.getState().setOverlay(run.state.nodes); }, [run.state.nodes, store]);
  useEffect(() => {
    const s = store.getState();
    s.setEstimates(estimateNodes(s.nodes.map((n) => n.data.node), s.catalogue, props.models ?? []));
  }, [revision, props.models, store]);

  /** What a test or a publication runs: the saved draft, after saving what is unsaved. */
  const prepare = useCallback(async () => {
    await syncRef.current?.flush();
    return syncRef.current?.current.baseHash ?? props.baseHash;
  }, [props.baseHash]);
  const design = useMemo(() => (props.service ? { service: props.service, prepare } : null), [props.service, prepare]);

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
    const hub = s.nodes.find((n) => n.type === 'hub');
    const computed = kindLayout(s.base.kind, s.nodes.map((n) => n.data.node), s.edges.map((e) => e.data!.edge), s.catalogue, s.base.settings, hub?.position);
    const positions = computed ?? await tidy({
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
    { id: 'canvas-search', title: t('canvas.search.title'), shortcut: '$mod+f', allowInInput: false, group: 'screen', run: () => setSearching(true) },
    ...(props.service ? [
      { id: 'canvas-test', title: t('test.test'), shortcut: 't', group: 'screen' as const, run: () => setDrawer('test') },
      { id: 'canvas-publish', title: t('publish.publish'), group: 'screen' as const, when: () => !props.viewOnly && !props.heldBy, run: () => setPublishing(true) },
    ] : []),
  ]);

  const counts = { errors: findings.filter((f) => f.severity === 'error').length, warnings: findings.filter((f) => f.severity === 'warning').length };
  const kind = useCanvas((s) => s.base.kind);
  const pattern = useCanvas((s) => s.base.settings?.pattern);
  const choosePattern = kind === 'team' && typeof pattern !== 'string' && readOnly === false;
  // A context layer's binding and its datasets, read from the document by their schema's annotation rather than a type's name.
  const binding = useCanvas((s) => s.base.settings?.binding);
  const contextBinding = typeof binding === 'string' && binding ? binding : 'main';
  const contextDatasets = useMemo(() => store.getState().nodes.flatMap((n) => {
    const descriptor = store.getState().catalogue.get(n.data.node.type);
    const fields = Object.entries((descriptor?.configSchema.properties ?? {}) as Record<string, Record<string, unknown>>).filter(([name, p]) => name === 'dataset' || p['x-accepts'] === 'dataset').map(([name]) => name);
    return fields.map((f) => n.data.node.config?.[f]).filter((v): v is string => typeof v === 'string' && v !== '');
  // revision is the trigger: the document's content changed.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }), [revision, store]);
  const empty = nodeCount === 0 && readOnly === false && !choosePattern;
  const anchor = [...store.getState().catalogue.values()].find((d) => d.typeId === 'begin' || visualType(d) === 'hub');
  const conflict = sync.status === 'conflict' && sync.theirs !== undefined;

  return (
    <DesignServiceContext.Provider value={design}>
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
          <Toolbar onTidy={() => void doTidy()} checklistCount={counts} onShowChecklist={() => setDrawer('checklist')}
            onTest={props.service ? () => setDrawer('test') : undefined}
            onPublish={props.service && !props.viewOnly ? () => setPublishing(true) : undefined}
            onActivate={props.service && !props.viewOnly && kind === 'context' ? () => setActivating(true) : undefined}
            canPublish={!props.heldBy && !running} searching={searching} onSearching={setSearching} />
          <KindBar />
          <div className={styles.surface}>
            <div style={{ position: 'absolute', inset: 0 }}>
              <FlowCanvas onRequestConnect={(id) => { setConnectFrom(id); setDrawer('outline'); }} />
            </div>
            {choosePattern && <PatternChooser />}
            {empty && (
              <EmptyStart templates={props.templates ?? []}
                onTemplate={(tpl) => { store.getState().replaceDocument({ ...(tpl.document as unknown as CanvasDocument), kind: store.getState().base.kind }, 'template'); announce(t('design.applied', { name: tpl.name })); }}
                onBlank={() => { if (anchor) add(anchor.typeId); }} />
            )}
          </div>
        </div>
        {configOpen && <div className={styles.panel}><ConfigPanel designs={props.designs} categories={props.categories} /></div>}
      </div>
      <section className={styles.drawer} aria-label={t('canvas.drawer')}>
        <div className={styles.drawerHead}>
          <TabList size="small" selectedValue={drawer ?? ''} onTabSelect={(_, d) => setDrawer(d.value as Drawer)}>
            <Tab value="checklist">{t('canvas.checklist.title')} {counts.errors + counts.warnings > 0 && <Badge size="small" color={counts.errors > 0 ? 'danger' : 'warning'}>{counts.errors + counts.warnings}</Badge>}</Tab>
            {props.service && <Tab value="test">{t('test.title')}</Tab>}
            {props.service && <Tab value="run">{t('test.timeline.title')}</Tab>}
            {props.service && <Tab value="versions">{t('versions.title')}</Tab>}
            {props.service && <Tab value="history">{t('versions.history.title')}</Tab>}
            {props.service && kind === 'context' && <Tab value="sample">{t('contextCanvas.sample.title')}</Tab>}
            {props.service && kind === 'context' && <Tab value="question">{t('contextCanvas.question.title')}</Tab>}
            {props.service && kind === 'context' && <Tab value="retrieve">{t('contextCanvas.retrieve')}</Tab>}
            <Tab value="outline">{t('canvas.outline.title')}</Tab>
          </TabList>
          <span className={styles.grow} />
          <Tooltip content={drawer ? t('canvas.hideDrawer') : t('canvas.showDrawer')} relationship="label">
            <Button appearance="subtle" icon={drawer ? <ChevronDownRegular /> : <ChevronUpRegular />} onClick={() => setDrawer(drawer ? null : 'checklist')} />
          </Tooltip>
        </div>
        {drawer && (
          <div className={styles.drawerBody}>
            {drawer === 'checklist' && <Checklist savedHash={sync.baseHash} />}
            {drawer === 'outline' && <Outline key={connectFrom ?? ''} onAdd={add} initialConnect={connectFrom} />}
            {drawer === 'test' && props.service && <TestPane service={props.service} kind={kind} run={run} prepare={prepare} />}
            {drawer === 'run' && <div style={{ padding: tokens.spacingHorizontalM }}><Timeline state={run.state} /></div>}
            {drawer === 'versions' && props.service && <VersionsPanel service={props.service} />}
            {drawer === 'history' && props.service && <DraftHistory service={props.service} />}
            {drawer === 'sample' && props.service && <SamplePane service={props.service} />}
            {drawer === 'question' && props.service && <DraftQuestion service={props.service} prepare={prepare} question={question} onQuestion={setQuestion} compare={compare} onCompare={setCompare} />}
            {drawer === 'retrieve' && props.service && (
              <div style={{ padding: tokens.spacingHorizontalM }}>
                <RetrievalTry ws={props.service.workspace} binding={contextBinding} datasets={contextDatasets} />
              </div>
            )}
          </div>
        )}
      </section>
      {props.service && activating && <ActivateDialog service={props.service} activeVersion={props.activeVersion} onClose={() => setActivating(false)} />}
      {props.service && publishing && (
        <PublishDialog open={publishing} service={props.service} prepare={prepare} onClose={() => setPublishing(false)}
          onPublished={(publication) => props.onPublished?.(publication)} />
      )}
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
    </DesignServiceContext.Provider>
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
