// Versions (design 12, section 6.4): the published versions with who published them and their notes; one chosen shows its difference from
// the draft by node; Restore puts that version's document in the draft as one undoable change, which saves like any other.
import { ArrowUndoRegular, HistoryRegular } from '@fluentui/react-icons';
import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { Version } from '@/api/pending';
import { announce } from '@/lib/announce';
import { formatRelative } from '@/lib/format';
import { Badge, Button, Caption1, makeStyles, Spinner, Text, tokens } from '@/ui/primitives';
import { ConfirmDialog } from '@/ui/Dialogs';
import { EmptyState, ErrorState } from '@/ui/States';
import type { CanvasDocument } from './document';
import type { DesignService } from './services';
import { useCanvas, useCanvasStore } from './store';
import { toDocument } from './serializer';
import { describeEdge, diffDocuments } from './versionDiff';

const useStyles = makeStyles({
  root: { display: 'grid', gridTemplateColumns: 'minmax(220px, 1fr) minmax(0, 2fr)', gap: tokens.spacingHorizontalL, padding: tokens.spacingHorizontalM },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXXS },
  item: { display: 'grid', justifyItems: 'start', width: '100%', textAlign: 'start' },
  diff: { display: 'grid', alignContent: 'start', gap: tokens.spacingVerticalS },
  group: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL },
  head: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, justifyContent: 'space-between' },
});

export function VersionsPanel({ service }: { service: DesignService }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const store = useCanvasStore();
  const readOnly = useCanvas((s) => s.readOnly);
  const nodes = useCanvas((s) => s.nodes);
  const edges = useCanvas((s) => s.edges);
  const base = useCanvas((s) => s.base);
  const [versions, setVersions] = useState<Version[] | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [chosen, setChosen] = useState<number | null>(null);
  const [loaded, setLoaded] = useState<{ number: number; document: CanvasDocument } | null>(null);
  const document = loaded?.number === chosen ? loaded.document : null;
  const [restoring, setRestoring] = useState(false);

  useEffect(() => {
    let live = true;
    service.versions().then((v) => { if (live) setVersions([...v].sort((a, b) => b.number - a.number)); }, (e: unknown) => { if (live) setError(e); });
    return () => { live = false; };
  }, [service]);

  useEffect(() => {
    if (chosen === null) return undefined;
    let live = true;
    service.version(chosen).then((v) => { if (live) setLoaded({ number: chosen, document: v.document }); }, (e: unknown) => { if (live) setError(e); });
    return () => { live = false; };
  }, [chosen, service]);

  // The draft as the canvas holds it now, so that the difference follows each change.
  const diff = useMemo(() => (document ? diffDocuments(document, toDocument(base, nodes, edges)) : null), [document, base, nodes, edges]);

  if (error) return <ErrorState error={error} compact />;
  if (!versions) return <Spinner size="tiny" label={t('versions.loading')} />;
  if (versions.length === 0) return <EmptyState icon={HistoryRegular} title={t('versions.none')} body={t('versions.noneBody')} compact />;
  const nameOf = (n: { id: string; name?: string }) => n.name ?? n.id;
  const version = versions.find((v) => v.number === chosen);

  return (
    <div className={styles.root}>
      <ol className={styles.list} aria-label={t('versions.title')}>
        {versions.map((v) => (
          <li key={v.number}>
            <Button appearance={v.number === chosen ? 'secondary' : 'transparent'} className={styles.item} aria-pressed={v.number === chosen} onClick={() => setChosen(v.number)}>
              <Text weight="semibold">{t('versions.number', { number: v.number })}</Text>
              <Caption1>{t('versions.by', { name: v.publishedBy.name, when: formatRelative(v.publishedAt) })}</Caption1>
              {v.notes && <Caption1>{v.notes}</Caption1>}
            </Button>
          </li>
        ))}
      </ol>
      <section className={styles.diff} aria-label={t('versions.difference')}>
        {chosen === null ? <Text>{t('versions.choose')}</Text> : !diff ? <Spinner size="tiny" label={t('versions.loading')} /> : (
          <>
            <div className={styles.head}>
              <Text weight="semibold">{t('versions.against', { number: chosen })}</Text>
              <Button icon={<ArrowUndoRegular />} disabled={readOnly !== false} onClick={() => setRestoring(true)}>{t('versions.restore')}</Button>
            </div>
            {diff.same ? <Text>{t('versions.same')}</Text> : (
              <>
                {diff.added.length > 0 && <><Badge color="success">{t('versions.added', { count: diff.added.length })}</Badge>
                  <ul className={styles.group}>{diff.added.map((n) => <li key={n.id}>{nameOf(n)}</li>)}</ul></>}
                {diff.removed.length > 0 && <><Badge color="danger">{t('versions.removed', { count: diff.removed.length })}</Badge>
                  <ul className={styles.group}>{diff.removed.map((n) => <li key={n.id}>{nameOf(n)}</li>)}</ul></>}
                {diff.changed.length > 0 && <><Badge color="warning">{t('versions.changed', { count: diff.changed.length })}</Badge>
                  <ul className={styles.group}>{diff.changed.map((c) => <li key={c.id}>{t('versions.changedFields', { name: nameOf(c.after), fields: c.fields.join(', ') })}</li>)}</ul></>}
                {(diff.edgesAdded.length > 0 || diff.edgesRemoved.length > 0) && (
                  <ul className={styles.group} aria-label={t('versions.connections')}>
                    {diff.edgesAdded.map((e) => <li key={`+${e.from}${e.to}${e.port ?? ''}`}>{t('versions.edgeAdded', describeEdge(e))}</li>)}
                    {diff.edgesRemoved.map((e) => <li key={`-${e.from}${e.to}${e.port ?? ''}`}>{t('versions.edgeRemoved', describeEdge(e))}</li>)}
                  </ul>
                )}
                {diff.settings && <Text>{t('versions.settingsChanged')}</Text>}
                {diff.variables && <Text>{t('versions.variablesChanged')}</Text>}
              </>
            )}
          </>
        )}
      </section>
      <ConfirmDialog open={restoring} title={t('versions.restoreTitle', { number: chosen ?? 0 })} confirmLabel={t('versions.restore')} onClose={() => setRestoring(false)}
        onConfirm={async () => {
          if (!document || !version) return;
          store.getState().replaceDocument({ ...document, kind: store.getState().base.kind }, `restore version ${version.number}`);
          announce(t('versions.restored', { number: version.number }));
        }}>
        <Text>{t('versions.restoreBody', { number: chosen ?? 0 })}</Text>
      </ConfirmDialog>
    </div>
  );
}
