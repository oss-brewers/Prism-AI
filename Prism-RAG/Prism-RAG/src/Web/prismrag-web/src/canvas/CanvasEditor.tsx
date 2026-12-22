import {
  Button,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  Spinner,
  Tab,
  TabList,
  Text,
  Title2,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useQuery } from '@tanstack/react-query';
import { ReactFlowProvider, useReactFlow } from '@xyflow/react';
import { useEffect, useMemo, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';

import { useNodeCatalogue } from '@/api/agents';

import { catalogueOf } from './catalogue';
import { documentToCanvas } from './canvasSerializer';
import { CanvasStoreProvider, createCanvasStore, useCanvas, useCanvasStoreApi, type CanvasStore } from './canvasStore';
import { ChecklistPanel } from './ChecklistPanel';
import type { DraftSource } from './draftSource';
import { FlowCanvas } from './FlowCanvas';
import { autoLayout } from './layout';
import { NodeConfigPanel } from './NodeConfigPanel';
import { NodePalette } from './NodePalette';
import { useDraftSync, type SyncStatus } from './useDraftSync';
import { VersionsPanel } from './VersionsPanel';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    height: 'calc(100vh - 96px)',
    minHeight: '560px',
  },
  toolbar: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, flexWrap: 'wrap' },
  grow: { flexGrow: 1 },
  body: {
    display: 'grid',
    gridTemplateColumns: '220px minmax(0, 1fr) 360px',
    gap: tokens.spacingHorizontalM,
    flexGrow: 1,
    minHeight: 0,
  },
  side: { overflowY: 'auto', display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM, minHeight: 0 },
  canvas: {
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke1}`,
    borderRadius: tokens.borderRadiusMedium,
    minHeight: 0,
    overflow: 'hidden',
  },
});

type Panel = string;

/** A panel a page adds beside the editor's own, such as an agent's test run. */
export interface EditorPanel {
  readonly value: string;
  readonly label: string;
  readonly render: () => ReactNode;
}

/** What a page adds to the editor: panels beside its own, and actions in its toolbar. */
export interface EditorExtensions {
  readonly panels?: readonly EditorPanel[];
  readonly actions?: ReactNode;
}

function Toolbar({
  title,
  status,
  store,
  actions,
}: {
  readonly title: string;
  readonly status: SyncStatus;
  readonly store: CanvasStore;
  readonly actions?: ReactNode;
}) {
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const flow = useReactFlow();
  const canUndo = useCanvas((state) => state.undoStack.length > 0);
  const canRedo = useCanvas((state) => state.redoStack.length > 0);
  return (
    <div className={styles.toolbar} role="toolbar" aria-label={t('toolbar.label')}>
      <Title2 as="h1">{title}</Title2>
      <Text role="status" className={styles.grow}>
        {t(`sync.${status}`)}
      </Text>
      <Button
        disabled={!canUndo}
        onClick={() => {
          store.getState().undo();
        }}
      >
        {t('toolbar.undo')}
      </Button>
      <Button
        disabled={!canRedo}
        onClick={() => {
          store.getState().redo();
        }}
      >
        {t('toolbar.redo')}
      </Button>
      <Button
        onClick={() => {
          const { nodes, edges } = store.getState();
          store.getState().setPositions(autoLayout(nodes, edges));
          requestAnimationFrame(() => void flow.fitView({ duration: 200 }));
        }}
      >
        {t('toolbar.arrange')}
      </Button>
      <Button onClick={() => void flow.fitView({ duration: 200 })}>{t('toolbar.fit')}</Button>
      {actions}
    </div>
  );
}

function Workspace({
  source,
  title,
  queryKey,
  initialEtag,
  initialHash,
  extensions,
}: {
  readonly source: DraftSource;
  readonly title: string;
  readonly queryKey: readonly unknown[];
  readonly initialEtag: string | undefined;
  readonly initialHash: string | undefined;
  readonly extensions: EditorExtensions;
}) {
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const store = useCanvasStoreApi();
  const flow = useReactFlow();
  const sync = useDraftSync(store, source, initialEtag, undefined, initialHash);
  const configuring = useCanvas((state) => state.configuringId);
  const configureRequests = useCanvas((state) => state.configureRequests);
  const [panel, setPanel] = useState<Panel>('checklist');

  // Each request to configure a node shows its panel, the node already in it included.
  useEffect(() => {
    if (configureRequests > 0 && store.getState().configuringId !== null) {
      setPanel('configure');
    }
  }, [configureRequests, store]);

  const validate = async () => {
    await sync.flush();
    store.getState().setIssues(await source.validate());
  };

  const restore = async (number: number) => {
    const catalogue = store.getState().catalogue;
    if (source.restore) {
      const draft = await source.restore(number);
      store.getState().load(documentToCanvas(draft.canvas, catalogue));
      store.getState().setIssues(draft.checklist);
      sync.adopt(draft.etag, draft.hash);
    } else {
      store.getState().load(documentToCanvas(await source.version(number), catalogue));
      store.getState().markDirty();
    }
  };

  // A node added from the palette goes to the middle of what the canvas shows.
  const place = () => {
    const pane = document.querySelector('[data-testid="flow-canvas"]')?.getBoundingClientRect();
    return pane
      ? flow.screenToFlowPosition({ x: pane.left + pane.width / 2, y: pane.top + pane.height / 2 })
      : undefined;
  };

  return (
    <div className={styles.page}>
      <Toolbar title={title} status={sync.status} store={store} actions={extensions.actions} />
      {sync.status === 'conflict' ? (
        <MessageBar intent="warning">
          <MessageBarBody>{t('sync.conflictText')}</MessageBarBody>
          <MessageBarActions>
            <Button onClick={() => void sync.reload()}>{t('sync.reload')}</Button>
            <Button onClick={() => void sync.overwrite()}>{t('sync.overwrite')}</Button>
          </MessageBarActions>
        </MessageBar>
      ) : null}
      <div className={styles.body}>
        <aside className={styles.side} aria-label={t('palette.title')}>
          <NodePalette place={place} />
        </aside>
        <div className={styles.canvas}>
          <FlowCanvas label={t('canvas.label', { name: title })} />
        </div>
        <aside className={styles.side}>
          <TabList
            selectedValue={panel}
            onTabSelect={(_, data) => {
              setPanel(String(data.value));
            }}
          >
            <Tab value="configure">{t('panels.configure')}</Tab>
            <Tab value="checklist">{t('panels.checklist')}</Tab>
            <Tab value="versions">{t('panels.versions')}</Tab>
            {(extensions.panels ?? []).map((extra) => (
              <Tab key={extra.value} value={extra.value}>
                {extra.label}
              </Tab>
            ))}
          </TabList>
          {panel === 'configure' ? (
            configuring === null ? (
              <Text>{t('config.none')}</Text>
            ) : (
              <NodeConfigPanel
                onClose={() => {
                  store.getState().openConfig(null);
                }}
              />
            )
          ) : null}
          {panel === 'checklist' ? (
            <ChecklistPanel
              onValidate={() => void validate()}
              onFocusNode={(id) => {
                const node = flow.getInternalNode(id);
                if (node) {
                  void flow.setCenter(
                    node.internals.positionAbsolute.x + (node.measured.width ?? 0) / 2,
                    node.internals.positionAbsolute.y + (node.measured.height ?? 0) / 2,
                    { duration: 200, zoom: flow.getZoom() },
                  );
                }
              }}
            />
          ) : null}
          {panel === 'versions' ? (
            <VersionsPanel
              source={source}
              queryKey={[...queryKey, 'versions']}
              beforePublish={sync.flush}
              onRestore={restore}
            />
          ) : null}
          {/* A page's panels stay mounted while hidden, so that a run in progress goes on when another tab is shown. */}
          {(extensions.panels ?? []).map((extra) => (
            <div key={extra.value} hidden={extra.value !== panel}>
              {extra.render()}
            </div>
          ))}
        </aside>
      </div>
    </div>
  );
}

interface CanvasEditorProps {
  readonly source: DraftSource;
  readonly title: string;
  /** The key of the canvas's server state, under which its draft and versions are cached. */
  readonly queryKey: readonly unknown[];
  /** What the page adds: panels beside the editor's own and actions in its toolbar. */
  readonly extensions?: EditorExtensions;
}

/**
 * The canvas editor of an agent or a pipeline (design 08, section 4.3; FR-AGT-001, 003, 004): the palette, the graph
 * surface and, beside it, the selected node's configuration, the checklist and the versions. The draft is loaded once
 * with the catalogue of its kind and saved as the person works.
 */
export function CanvasEditor({ source, title, queryKey, extensions = {} }: CanvasEditorProps) {
  const { t } = useTranslation('canvas');
  const catalogue = useNodeCatalogue(source.kind);
  const draft = useQuery({
    queryKey: [...queryKey, 'draft'],
    queryFn: source.load,
    staleTime: Number.POSITIVE_INFINITY,
  });
  const [store] = useState(() => createCanvasStore());
  // The canvas is drawn once the draft is in the store, so that the graph library fits the view to its nodes.
  const [loaded, setLoaded] = useState(false);
  const types = useMemo(() => (catalogue.data ? catalogueOf(catalogue.data) : undefined), [catalogue.data]);

  useEffect(() => {
    if (!loaded && types && draft.data) {
      store.getState().load(documentToCanvas(draft.data.canvas, types), types);
      store.getState().setIssues(draft.data.checklist);
      setLoaded(true);
    }
  }, [draft.data, loaded, store, types]);

  if (catalogue.isError || draft.isError) {
    return <Text role="alert">{t('editor.failed')}</Text>;
  }

  if (!types || !draft.data || !loaded) {
    return <Spinner label={t('editor.loading')} />;
  }

  return (
    <CanvasStoreProvider value={store}>
      <ReactFlowProvider>
        <Workspace
          source={source}
          title={title}
          queryKey={queryKey}
          initialEtag={draft.data.etag}
          initialHash={draft.data.hash}
          extensions={extensions}
        />
      </ReactFlowProvider>
    </CanvasStoreProvider>
  );
}
