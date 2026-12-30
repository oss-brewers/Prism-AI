// Versions (design 12, section 6.4): the published versions with who published them and their notes; one chosen shows its difference from
// the draft by node, or from another version, which the server compares; Restore puts that version's document in the draft as one undoable
// change, which saves like any other (the canvas holds the draft, so it is not restored behind its back through …:restore). The draft's
// history lists its saves, a save a minute kept for 30 days; one chosen is opened, shows its difference from the draft in the same words,
// and is restored the same way.
import { ArrowUndoRegular, HistoryRegular, SaveRegular } from '@fluentui/react-icons';
import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { Version } from '@/api/pending';
import { isApiError } from '@/api/problems';
import { announce } from '@/lib/announce';
import { formatRelative } from '@/lib/format';
import { Badge, Button, Caption1, Field, makeStyles, MessageBar, MessageBarBody, Select, Spinner, Text, tokens } from '@/ui/primitives';
import { ConfirmDialog } from '@/ui/Dialogs';
import { EmptyState, ErrorState } from '@/ui/States';
import type { CanvasDocument } from './document';
import type { DesignService, DraftSave, VersionDifference } from './services';
import { useCanvas, useCanvasStore } from './store';
import { toDocument } from './serializer';
import { describeEdge, diffDocuments, type DocumentDiff } from './versionDiff';

const useStyles = makeStyles({
  root: { display: 'grid', gridTemplateColumns: 'minmax(220px, 1fr) minmax(0, 2fr)', gap: tokens.spacingHorizontalL, padding: tokens.spacingHorizontalM },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXXS },
  item: { display: 'grid', justifyItems: 'start', width: '100%', textAlign: 'start' },
  diff: { display: 'grid', alignContent: 'start', gap: tokens.spacingVerticalS },
  group: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL },
  head: { display: 'flex', alignItems: 'end', gap: tokens.spacingHorizontalS, justifyContent: 'space-between', flexWrap: 'wrap' },
  intro: { gridColumn: '1 / -1' },
});

type Names = (id: string) => string;

/** The server's difference between two versions, by node and connection, in the same words as the draft's. */
function ServerDifference({ difference, nameOf }: { difference: VersionDifference; nameOf: Names }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const nodes = (change: string) => difference.nodes.filter((n) => n.change === change);
  const added = nodes('added');
  const removed = nodes('removed');
  const changed = nodes('changed');
  const fieldsOf = (item: VersionDifference['nodes'][number]) => [...new Set([
    ...(item.typeFrom ? ['type'] : []), ...(item.renamedFrom ? ['name'] : []),
    ...(item.patch ?? []).map((p) => p.path.split('/').filter(Boolean)[0] ?? '').filter(Boolean),
  ])].join(', ');
  if (difference.nodes.length === 0 && difference.edges.length === 0) return <Text>{t('versions.sameAsOther')}</Text>;
  return (
    <>
      {added.length > 0 && <><Badge color="success">{t('versions.added', { count: added.length })}</Badge>
        <ul className={styles.group}>{added.map((n) => <li key={n.id}>{nameOf(n.id)}</li>)}</ul></>}
      {removed.length > 0 && <><Badge color="danger">{t('versions.removed', { count: removed.length })}</Badge>
        <ul className={styles.group}>{removed.map((n) => <li key={n.id}>{nameOf(n.id)}</li>)}</ul></>}
      {changed.length > 0 && <><Badge color="warning">{t('versions.changed', { count: changed.length })}</Badge>
        <ul className={styles.group}>{changed.map((n) => <li key={n.id}>{t('versions.changedFields', { name: nameOf(n.id), fields: fieldsOf(n) })}</li>)}</ul></>}
      {difference.edges.length > 0 && (
        <ul className={styles.group} aria-label={t('versions.connections')}>
          {difference.edges.map((e) => <li key={`${e.change}${e.id}`}>{t(e.change === 'removed' ? 'versions.connectionRemoved' : e.change === 'added' ? 'versions.connectionAdded' : 'versions.connectionChanged', { edge: e.id })}</li>)}
        </ul>
      )}
    </>
  );
}

/** A document's difference from the draft, by node: what Versions shows for a version and History for a save. */
function DraftDifference({ diff, same }: { diff: DocumentDiff; same: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const nameOf = (n: { id: string; name?: string }) => n.name ?? n.id;
  if (diff.same) return <Text>{same}</Text>;
  return (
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
  );
}

/** The draft's saves, newest first, with who saved each and when. One chosen is read with its document (…/draft/history/{revision}): its
 *  difference from the draft as the canvas holds it, and Restore, which puts the save's document in the draft as one undoable change. A
 *  save the history no longer keeps (30 days) says so, and the list is read again. */
export function DraftHistory({ service }: { service: DesignService }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const store = useCanvasStore();
  const readOnly = useCanvas((s) => s.readOnly);
  const nodes = useCanvas((s) => s.nodes);
  const edges = useCanvas((s) => s.edges);
  const base = useCanvas((s) => s.base);
  const [saves, setSaves] = useState<DraftSave[] | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [attempt, setAttempt] = useState(0);
  const [chosen, setChosen] = useState<string | null>(null);
  const [opened, setOpened] = useState<{ revision: string; document?: CanvasDocument; upgradedFrom?: string; error?: unknown } | null>(null);
  const [restoring, setRestoring] = useState(false);
  const save = opened?.revision === chosen ? opened : null;
  useEffect(() => {
    let live = true;
    service.history().then((h) => { if (live) setSaves(h); }, (e: unknown) => { if (live) setError(e); });
    return () => { live = false; };
  }, [service, attempt]);
  useEffect(() => {
    if (chosen === null) return undefined;
    let live = true;
    service.historySave(chosen).then(
      (s) => { if (live) setOpened({ revision: chosen, document: s.document, ...(s.upgradedFrom ? { upgradedFrom: s.upgradedFrom } : {}) }); },
      (e: unknown) => {
        if (!live) return;
        setOpened({ revision: chosen, error: e });
        // The history dropped the save since the list was read: the list is read again, without it.
        if (isApiError(e, 'studio.not_found')) setAttempt((n) => n + 1);
      },
    );
    return () => { live = false; };
  }, [chosen, service]);
  // The draft as the canvas holds it now, so that the difference follows each change.
  const diff = useMemo(() => (save?.document ? diffDocuments(save.document, toDocument(base, nodes, edges)) : null), [save, base, nodes, edges]);

  if (error) return <ErrorState error={error} compact onRetry={() => { setError(null); setAttempt((n) => n + 1); }} />;
  if (!saves) return <Spinner size="tiny" label={t('versions.history.loading')} />;
  if (saves.length === 0) return <EmptyState icon={SaveRegular} title={t('versions.history.none')} body={t('versions.history.noneBody')} compact />;
  return (
    <section className={styles.root} aria-label={t('versions.history.title')}>
      <Caption1 block className={styles.intro}>{t('versions.history.intro')}</Caption1>
      <ol className={styles.list} aria-label={t('versions.history.list')}>
        {saves.map((s) => {
          const revision = String(s.revision);
          return (
            <li key={revision}>
              <Button appearance={revision === chosen ? 'secondary' : 'transparent'} className={styles.item} aria-pressed={revision === chosen} onClick={() => setChosen(revision)}>
                <Text weight="semibold">{t('versions.history.revision', { revision })}</Text>
                <Caption1>{t('versions.by', { name: s.updatedBy.name, when: formatRelative(s.updatedAt) })}</Caption1>
              </Button>
            </li>
          );
        })}
      </ol>
      <section className={styles.diff} aria-label={t('versions.difference')}>
        {chosen === null ? <Text>{t('versions.history.choose')}</Text> : save?.error !== undefined ? (
          isApiError(save.error, 'studio.not_found')
            ? <MessageBar intent="warning"><MessageBarBody>{t('versions.history.gone', { revision: chosen })}</MessageBarBody></MessageBar>
            : <ErrorState error={save.error} compact />
        ) : !diff ? <Spinner size="tiny" label={t('versions.history.opening')} /> : (
          <>
            <div className={styles.head}>
              <Text weight="semibold">{t('versions.history.against', { revision: chosen })}</Text>
              <Button icon={<ArrowUndoRegular />} disabled={readOnly !== false} onClick={() => setRestoring(true)}>{t('versions.restore')}</Button>
            </div>
            {save?.upgradedFrom !== undefined && <Caption1>{t('versions.history.upgraded', { from: save.upgradedFrom })}</Caption1>}
            <DraftDifference diff={diff} same={t('versions.history.same')} />
          </>
        )}
      </section>
      <ConfirmDialog open={restoring} title={t('versions.history.restoreTitle', { revision: chosen ?? '' })} confirmLabel={t('versions.restore')} onClose={() => setRestoring(false)}
        onConfirm={async () => {
          if (!save?.document || chosen === null) return;
          store.getState().replaceDocument({ ...save.document, kind: store.getState().base.kind }, `restore save ${chosen}`);
          announce(t('versions.history.restored', { revision: chosen }));
        }}>
        <Text>{t('versions.history.restoreBody', { revision: chosen ?? '' })}</Text>
      </ConfirmDialog>
    </section>
  );
}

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
  // What the chosen version is compared with: the draft as the canvas holds it, or another version, which the server compares.
  const [against, setAgainst] = useState<number | 'draft'>('draft');
  const [serverDiff, setServerDiff] = useState<{ key: string; difference?: VersionDifference; error?: unknown } | null>(null);
  const pairKey = chosen !== null && against !== 'draft' ? `${chosen}:${against}` : null;
  const compared = serverDiff && serverDiff.key === pairKey ? serverDiff : null;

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

  useEffect(() => {
    if (chosen === null || against === 'draft') return undefined;
    let live = true;
    const pair = `${chosen}:${against}`;
    service.diff(chosen, against).then((d) => { if (live) setServerDiff({ key: pair, difference: d }); }, (e: unknown) => { if (live) setServerDiff({ key: pair, error: e }); });
    return () => { live = false; };
  }, [chosen, against, service]);

  // The draft as the canvas holds it now, so that the difference follows each change.
  const diff = useMemo(() => (document ? diffDocuments(document, toDocument(base, nodes, edges)) : null), [document, base, nodes, edges]);

  if (error) return <ErrorState error={error} compact />;
  if (!versions) return <Spinner size="tiny" label={t('versions.loading')} />;
  if (versions.length === 0) return <EmptyState icon={HistoryRegular} title={t('versions.none')} body={t('versions.noneBody')} compact />;
  const version = versions.find((v) => v.number === chosen);
  // A node of the server's difference by its name in the chosen version or the draft, else its id.
  const nameById: Names = (id) => (document?.nodes.find((n) => n.id === id)?.name ?? nodes.find((n) => n.id === id)?.data.node.name ?? id);
  const others = versions.filter((v) => v.number !== chosen);

  return (
    <div className={styles.root}>
      <ol className={styles.list} aria-label={t('versions.title')}>
        {versions.map((v) => (
          <li key={v.number}>
            <Button appearance={v.number === chosen ? 'secondary' : 'transparent'} className={styles.item} aria-pressed={v.number === chosen}
              onClick={() => { setChosen(v.number); if (against === v.number) setAgainst('draft'); }}>
              <Text weight="semibold">{t('versions.number', { number: v.number })}</Text>
              <Caption1>{t('versions.by', { name: v.publishedBy.name, when: formatRelative(v.publishedAt) })}</Caption1>
              {v.notes && <Caption1>{v.notes}</Caption1>}
            </Button>
          </li>
        ))}
      </ol>
      <section className={styles.diff} aria-label={against === 'draft' ? t('versions.difference') : t('versions.differenceOther')}>
        {chosen !== null && (
          <div className={styles.head}>
            <Field label={t('versions.compareWith')}>
              <Select value={String(against)} onChange={(_, d) => setAgainst(d.value === 'draft' ? 'draft' : Number(d.value))}>
                <option value="draft">{t('versions.theDraft')}</option>
                {others.map((v) => <option key={v.number} value={v.number}>{t('versions.number', { number: v.number })}</option>)}
              </Select>
            </Field>
            <Button icon={<ArrowUndoRegular />} disabled={readOnly !== false || !document} onClick={() => setRestoring(true)}>{t('versions.restore')}</Button>
          </div>
        )}
        {chosen === null ? <Text>{t('versions.choose')}</Text> : against !== 'draft' ? (
          compared?.error !== undefined ? <ErrorState error={compared.error} compact /> : !compared?.difference ? <Spinner size="tiny" label={t('versions.loading')} /> : (
            <>
              <Text weight="semibold">{t('versions.againstOther', { number: chosen, other: against })}</Text>
              <ServerDifference difference={compared.difference} nameOf={nameById} />
            </>
          )
        ) : !diff ? <Spinner size="tiny" label={t('versions.loading')} /> : (
          <>
            <Text weight="semibold">{t('versions.against', { number: chosen })}</Text>
            <DraftDifference diff={diff} same={t('versions.same')} />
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
