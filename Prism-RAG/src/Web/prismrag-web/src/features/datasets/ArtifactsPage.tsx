import {
  Badge,
  Button,
  Field,
  Spinner,
  Tab,
  TabList,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  Textarea,
  Title2,
  Title3,
  Tree,
  TreeItem,
  TreeItemLayout,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { ReactFlow, type Edge, type Node } from '@xyflow/react';
import '@xyflow/react/dist/style.css';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';

import {
  artifactKinds,
  useArtifact,
  useArtifactGraph,
  useArtifacts,
  useCompilationStatus,
  useRegenerate,
  useUpdateArtifact,
  type Artifact,
  type ArtifactGraph,
  type ArtifactKind,
} from '@/api/compilation';
import { messageOf } from '@/api/hooks';
import { EmptyState, ErrorState } from '@/components';

import { DatasetNavigation } from './DatasetPages';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  row: { display: 'flex', columnGap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  split: { display: 'grid', gridTemplateColumns: 'minmax(200px, 1fr) 2fr', columnGap: tokens.spacingHorizontalL },
  graph: {
    height: '420px',
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  body: { whiteSpace: 'pre-wrap' },
});

/** The artifacts of a kind as a tree: each under its parent, by key; those whose parent is not listed at the top. */
export function treeOf(
  artifacts: readonly Artifact[],
): { readonly artifact: Artifact; readonly children: ReturnType<typeof treeOf> }[] {
  const keys = new Set(artifacts.map((artifact) => artifact.key));
  const build = (parent: string | null): ReturnType<typeof treeOf> =>
    artifacts
      .filter((artifact) =>
        parent === null ? !artifact.parent || !keys.has(artifact.parent) : artifact.parent === parent,
      )
      .map((artifact) => ({ artifact, children: build(artifact.key) }));
  return build(null);
}

function ArtifactTree({
  artifacts,
  label,
  onSelect,
}: {
  readonly artifacts: readonly Artifact[];
  readonly label: string;
  readonly onSelect: (id: string) => void;
}) {
  const render = (nodes: ReturnType<typeof treeOf>) =>
    nodes.map(({ artifact, children }) => (
      <TreeItem key={artifact.id} itemType={children.length > 0 ? 'branch' : 'leaf'} value={artifact.id}>
        <TreeItemLayout
          onClick={() => {
            onSelect(artifact.id);
          }}
        >
          {artifact.title}
        </TreeItemLayout>
        {children.length > 0 ? <Tree>{render(children)}</Tree> : null}
      </TreeItem>
    ));
  return <Tree aria-label={label}>{render(treeOf(artifacts))}</Tree>;
}

/** The entities and relations of a graph, drawn, and listed for whoever does not see the drawing. */
export function GraphView({ graph, label }: { readonly graph: ArtifactGraph; readonly label: string }) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const names = new Map(graph.nodes.map((node) => [node.id, node.name]));
  const nodes: Node[] = graph.nodes.map((node, index) => {
    const angle = (2 * Math.PI * index) / Math.max(1, graph.nodes.length);
    return {
      id: node.id,
      position: { x: 200 + 160 * Math.cos(angle), y: 200 + 160 * Math.sin(angle) },
      data: { label: node.name },
    };
  });
  const edges: Edge[] = graph.edges.map((edge, index) => ({
    id: `e${String(index)}`,
    source: edge.from,
    target: edge.to,
    label: edge.relation,
  }));
  return (
    <>
      <div className={styles.graph} aria-hidden="true">
        <ReactFlow
          nodes={nodes}
          edges={edges}
          fitView
          nodesDraggable={false}
          nodesConnectable={false}
          proOptions={{ hideAttribution: true }}
        />
      </div>
      <Table aria-label={label} size="small">
        <TableHeader>
          <TableRow>
            <TableHeaderCell>{t('artifacts.from')}</TableHeaderCell>
            <TableHeaderCell>{t('artifacts.relation')}</TableHeaderCell>
            <TableHeaderCell>{t('artifacts.to')}</TableHeaderCell>
          </TableRow>
        </TableHeader>
        <TableBody>
          {graph.edges.map((edge, index) => (
            <TableRow key={`e${String(index)}`}>
              <TableCell>{names.get(edge.from)}</TableCell>
              <TableCell>{edge.relation}</TableCell>
              <TableCell>{names.get(edge.to)}</TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
    </>
  );
}

/** A mind map's hierarchy, from the JSON its artifact holds. */
interface Topic {
  readonly label: string;
  readonly children?: readonly Topic[];
}

function MindMap({ body, label }: { readonly body: string; readonly label: string }) {
  let root: Topic;
  try {
    root = JSON.parse(body) as Topic;
  } catch {
    return <Text>{body}</Text>;
  }

  const render = (topic: Topic, path: string): React.ReactNode => (
    <TreeItem key={path} itemType={topic.children?.length ? 'branch' : 'leaf'} value={path}>
      <TreeItemLayout>{topic.label}</TreeItemLayout>
      {topic.children?.length ? (
        <Tree>{topic.children.map((child, index) => render(child, `${path}.${String(index)}`))}</Tree>
      ) : null}
    </TreeItem>
  );
  return (
    <Tree aria-label={label} defaultOpenItems={['0']}>
      {render(root, '0')}
    </Tree>
  );
}

function Reader({
  dataset,
  artifact,
  editable,
}: {
  readonly dataset: string;
  readonly artifact: string;
  readonly editable: boolean;
}) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const detail = useArtifact(dataset, artifact);
  const update = useUpdateArtifact(dataset);
  const [draft, setDraft] = useState<string>();
  if (detail.isPending) return <Spinner label={t('artifacts.loading')} />;
  if (detail.isError) return <ErrorState title={t('artifacts.failed')} message={messageOf(detail.error)} />;
  const { artifact: summary, body } = detail.data;
  return (
    <section aria-label={summary.title}>
      <div className={styles.row}>
        <Title3 as="h2">{summary.title}</Title3>
        {summary.manual ? <Badge appearance="tint">{t('artifacts.manual')}</Badge> : null}
      </div>
      {editable && draft !== undefined ? (
        <>
          <Field label={t('artifacts.body')}>
            <Textarea
              value={draft}
              resize="vertical"
              rows={12}
              onChange={(_, data) => {
                setDraft(data.value);
              }}
            />
          </Field>
          <div className={styles.row}>
            <Button
              appearance="primary"
              disabled={update.isPending}
              onClick={() => {
                update.mutate(
                  { artifact, body: draft },
                  {
                    onSuccess: () => {
                      setDraft(undefined);
                    },
                  },
                );
              }}
            >
              {t('artifacts.save')}
            </Button>
            <Button
              onClick={() => {
                setDraft(undefined);
              }}
            >
              {t('artifacts.cancel')}
            </Button>
          </div>
          {update.isError ? <ErrorState title={t('artifacts.failed')} message={messageOf(update.error)} /> : null}
        </>
      ) : (
        <>
          <Text as="p" className={styles.body}>
            {body}
          </Text>
          {editable ? (
            <Button
              onClick={() => {
                setDraft(body);
              }}
            >
              {t('artifacts.edit')}
            </Button>
          ) : null}
        </>
      )}
    </section>
  );
}

function KindView({ dataset, kind }: { readonly dataset: string; readonly kind: ArtifactKind }) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const artifacts = useArtifacts(dataset, kind);
  const graph = useArtifactGraph(dataset);
  const [selected, setSelected] = useState<string>();
  const shown = useMemo(
    () =>
      (artifacts.data ?? []).filter(
        (artifact) =>
          !artifact.key.startsWith('contribution/') &&
          !artifact.key.startsWith('wiki-contribution/') &&
          artifact.key !== 'wiki-blueprint',
      ),
    [artifacts.data],
  );
  if (artifacts.isPending) return <Spinner label={t('artifacts.loading')} />;
  if (artifacts.isError) return <ErrorState title={t('artifacts.failed')} message={messageOf(artifacts.error)} />;
  if (shown.length === 0) return <EmptyState title={t('artifacts.none')} />;
  if (kind === 'graph') {
    if (graph.isPending) return <Spinner label={t('artifacts.loading')} />;
    return graph.data ? <GraphView graph={graph.data} label={t('artifacts.relations')} /> : null;
  }

  const first = shown[0];
  if (kind === 'mind_map' && first)
    return <MindMapView dataset={dataset} artifact={selected ?? first.id} artifacts={shown} onSelect={setSelected} />;
  if (kind === 'timeline') {
    return (
      <ol aria-label={t('artifacts.timeline')}>
        {[...shown]
          .sort((left, right) => left.title.localeCompare(right.title))
          .map((event) => (
            <li key={event.id}>{event.title}</li>
          ))}
      </ol>
    );
  }

  return (
    <div className={styles.split}>
      <ArtifactTree artifacts={shown} label={t(`artifacts.kinds.${kind}`)} onSelect={setSelected} />
      {selected ? (
        <Reader
          key={selected}
          dataset={dataset}
          artifact={selected}
          editable={kind === 'wiki' || kind === 'tree' || kind === 'page_index'}
        />
      ) : (
        <Text>{t('artifacts.choose')}</Text>
      )}
    </div>
  );
}

function MindMapView({
  dataset,
  artifact,
  artifacts,
  onSelect,
}: {
  readonly dataset: string;
  readonly artifact: string;
  readonly artifacts: readonly Artifact[];
  readonly onSelect: (id: string) => void;
}) {
  const { t } = useTranslation('datasets');
  const detail = useArtifact(dataset, artifact);
  return (
    <>
      {artifacts.length > 1 ? (
        <TabList
          selectedValue={artifact}
          onTabSelect={(_, data) => {
            onSelect(data.value as string);
          }}
        >
          {artifacts.map((map) => (
            <Tab key={map.id} value={map.id}>
              {map.title}
            </Tab>
          ))}
        </TabList>
      ) : null}
      {detail.data ? (
        <MindMap body={detail.data.body} label={t('artifacts.kinds.mind_map')} />
      ) : (
        <Spinner label={t('artifacts.loading')} />
      )}
    </>
  );
}

function StatusPanel({ dataset }: { readonly dataset: string }) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const status = useCompilationStatus(dataset);
  const regenerate = useRegenerate(dataset);
  if (status.isPending) return <Spinner label={t('artifacts.loading')} />;
  if (status.isError) return <ErrorState title={t('artifacts.failed')} message={messageOf(status.error)} />;
  return (
    <section aria-label={t('artifacts.status')}>
      <div className={styles.row}>
        <Title3 as="h2">{t('artifacts.status')}</Title3>
        <Button
          disabled={regenerate.isPending || status.data.kinds.length === 0}
          onClick={() => {
            regenerate.mutate(undefined);
          }}
        >
          {t('artifacts.regenerateAll')}
        </Button>
        <Link to="/compilation-templates">{t('artifacts.templates')}</Link>
      </div>
      {status.data.kinds.length === 0 ? (
        <Text>{t('artifacts.notCompiled')}</Text>
      ) : (
        <Table aria-label={t('artifacts.status')} size="small">
          <TableHeader>
            <TableRow>
              <TableHeaderCell>{t('artifacts.kind')}</TableHeaderCell>
              <TableHeaderCell>{t('artifacts.state')}</TableHeaderCell>
              <TableHeaderCell>{t('artifacts.backlog')}</TableHeaderCell>
              <TableHeaderCell>{t('artifacts.lastSuccess')}</TableHeaderCell>
              <TableHeaderCell>{t('artifacts.actions')}</TableHeaderCell>
            </TableRow>
          </TableHeader>
          <TableBody>
            {status.data.kinds.map((kind) => (
              <TableRow key={kind.kind}>
                <TableCell>{t(`artifacts.kinds.${kind.kind}`, { defaultValue: kind.kind })}</TableCell>
                <TableCell>
                  {t(`artifacts.states.${kind.state}`, { defaultValue: kind.state })}
                  {kind.lastError ? ` — ${kind.lastError}` : ''}
                </TableCell>
                <TableCell>{String(kind.backlog)}</TableCell>
                <TableCell>{kind.lastSuccessAt ? new Date(kind.lastSuccessAt).toLocaleString() : '—'}</TableCell>
                <TableCell>
                  <Button
                    size="small"
                    disabled={regenerate.isPending}
                    aria-label={t('artifacts.regenerateKind', {
                      kind: t(`artifacts.kinds.${kind.kind}`, { defaultValue: kind.kind }),
                    })}
                    onClick={() => {
                      regenerate.mutate(kind.kind as ArtifactKind);
                    }}
                  >
                    {t('artifacts.regenerate')}
                  </Button>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      )}
      {regenerate.isSuccess ? <Text role="status">{t('artifacts.regenerated')}</Text> : null}
      {regenerate.isError ? <ErrorState title={t('artifacts.failed')} message={messageOf(regenerate.error)} /> : null}
    </section>
  );
}

/**
 * A dataset's compiled knowledge (FR-KC-021…023): a tab per kind (trees and page indexes as collapsible trees, the mind
 * map as a hierarchy, the graph drawn and listed, the timeline in order, the wiki read and edited, the skills
 * directory), the compilation status of each kind, and the regeneration of one kind or of every one.
 */
export function ArtifactsPage() {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const { datasetId = '' } = useParams();
  const [kind, setKind] = useState<ArtifactKind>('wiki');
  return (
    <div className={styles.page}>
      <Title2 as="h1">{t('artifacts.title')}</Title2>
      <DatasetNavigation dataset={datasetId} />
      <StatusPanel dataset={datasetId} />
      <TabList
        aria-label={t('artifacts.kindsLabel')}
        selectedValue={kind}
        onTabSelect={(_, data) => {
          setKind(data.value as ArtifactKind);
        }}
      >
        {artifactKinds.map((value) => (
          <Tab key={value} value={value}>
            {t(`artifacts.kinds.${value}`)}
          </Tab>
        ))}
      </TabList>
      <KindView key={kind} dataset={datasetId} kind={kind} />
    </div>
  );
}
