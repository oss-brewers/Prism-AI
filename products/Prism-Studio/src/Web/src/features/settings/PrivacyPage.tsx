// A person's data (T11.6; L06, sections 6 and 7.1), beside the retention: an administrator or the owner asks Studio to export or to delete what
// the workspace holds of one person (a member, or a visitor of a shared app by the identifier the app knows them by), across Studio's own
// parts and every component. A request is an operation: it is followed here until it ends, each part saying how many records it exported or
// removed; an export is downloaded once it has succeeded, and what its file says it lacks is said on the page; a deletion cannot be undone,
// so it is confirmed by typing who it is for. Studio lists the workspace's requests, the newest first, with who asked each: every
// administrator sees the same list, a page at a time, for everyone or for one person. A server from before it listed them answers 404, and
// the page then follows the requests asked from this browser, as it did.
import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowClockwiseRegular, ArrowDownloadRegular, DeleteRegular, DismissRegular } from '@fluentui/react-icons';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { areaKey, key } from '@/api/keys';
import {
  forgetKnownRequests, forgetRequest, hasEnded, knownRequests, listsNoRequests, notIncluded, rememberRequest, subjectOfMember, subjectProblem, systemRequester, userOfSubject,
  type KnownRequest, type PrivacyKind, type PrivacyRequest,
} from '@/api/privacy';
import { fieldProblems } from '@/forms/serverErrors';
import type { TextKey } from '@/i18n/i18n';
import { formatRelative } from '@/lib/format';
import { fileNamePart, saveFile } from '@/lib/saveFile';
import { TypeToConfirmDialog } from '@/ui/Dialogs';
import { OperationCard, type OperationView } from '@/ui/OperationCard';
import { Button, Caption1, Card, Field, Input, makeStyles, Select, Subtitle2, Text, tokens } from '@/ui/primitives';
import { ErrorState, SkeletonBlock } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

/** How often a request is read while it runs; tests shorten it. */
export const privacyTiming = { pollMs: 2000 };

/** How many requests a page of the list holds; tests shorten it. */
export const privacyList = { pageSize: 20 };

const visitor = '__visitor';

const partText: Readonly<Record<string, TextKey>> = {
  workspaces: 'privacy.part.workspaces', apps: 'privacy.part.apps', inbox: 'privacy.part.inbox', 'prism-agents': 'privacy.part.prismAgents', 'prism-rag': 'privacy.part.prismRag',
};

const useStyles = makeStyles({
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(340px, 1fr))', alignItems: 'start' },
  card: { display: 'grid', gap: tokens.spacingVerticalM },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, flexWrap: 'wrap', alignItems: 'center' },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalL },
  item: { display: 'grid', gap: tokens.spacingVerticalS },
  goes: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL },
  muted: { color: tokens.colorNeutralForeground3 },
});

function asOperationState(state: string | undefined): OperationView['state'] {
  return state === 'running' || state === 'succeeded' || state === 'failed' ? state : 'queued';
}

/** A request: what the list says of it, followed as an operation until it ends; for an export that has succeeded, its file and what the
 *  file says it lacks. With a server that lists no requests there is only what this browser remembers, and the request is read to show it. */
function Request({ workspace, known, listed, personOf, onForget }: {
  workspace: string;
  known: KnownRequest;
  listed?: PrivacyRequest | undefined;
  /** The name of the person a subject names, when the page knows it. */
  personOf: (subject: string) => string | undefined;
  onForget?: ((id: string) => void) | undefined;
}) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const read = async (signal?: AbortSignal) => (await api.GET('/api/v1/workspaces/{workspace}/privacy/requests/{id}', {
    ...(signal ? { signal } : {}), params: { path: { workspace, id: known.id } },
  })).data!;
  // The list's entry is enough once the request has ended; until then the request itself is read, again and again while it waits or runs.
  const request = useQuery({
    queryKey: key(workspace, 'operations', 'privacy', known.id),
    queryFn: ({ signal }) => read(signal),
    enabled: !hasEnded(listed),
    refetchInterval: (q) => {
      const state = (q.state.data ?? listed)?.state;
      return state === undefined || state === 'queued' || state === 'running' ? privacyTiming.pollMs : false;
    },
    staleTime: 0,
  });
  const followed = request.data;
  const data: PrivacyRequest | undefined = hasEnded(listed) || followed === undefined ? listed : followed;
  // The list leaves out what an export holds: the request is read for it, unless it was followed to its end here.
  const download = useMutation({
    mutationFn: async () => (followed?.state === 'succeeded' ? followed : read()),
    onSuccess: (full) => saveFile(`privacy-export-${fileNamePart(personOf(full.subject) ?? userOfSubject(full.subject) ?? full.subject)}.json`, new Blob(
      [JSON.stringify({ request: full.id, subject: full.subject, requestedAt: full.createdAt, completedAt: full.completedAt ?? null, parts: full.export ?? {} }, null, 2)],
      { type: 'application/json' })),
  });
  const user = userOfSubject(known.subject);
  const who = personOf(known.subject) ?? known.name ?? (user === undefined ? known.subject : t('privacy.account', { id: user }));
  const title = known.kind === 'export' ? t('privacy.exportFor', { name: who }) : t('privacy.deletionFor', { name: who });
  const done = hasEnded(data);
  const endedHere = hasEnded(followed) && !hasEnded(listed);
  // A deletion takes the person's membership and grants with it: the lists that show them are read again.
  useEffect(() => {
    if (!endedHere || known.kind !== 'delete') return;
    void client.invalidateQueries({ queryKey: areaKey(workspace, 'members') });
    void client.invalidateQueries({ queryKey: areaKey(workspace, 'grants') });
  }, [client, endedHere, known.kind, workspace]);

  if (!data) {
    if (!request.error) return <li className={styles.item}><SkeletonBlock lines={2} label={t('app.loading')} /></li>;
    return (
      <li className={styles.item}>
        <Text weight="semibold">{title}</Text>
        <ErrorState error={request.error} onRetry={() => void request.refetch()} compact />
        {onForget && <span><Button size="small" icon={<DismissRegular />} onClick={() => onForget(known.id)}>{t('privacy.forget')}</Button></span>}
      </li>
    );
  }

  const operation: OperationView = {
    state: asOperationState(data.state),
    steps: (data.report ?? []).map((p) => {
      const part = partText[p.part] ? t(partText[p.part]!) : p.part;
      const count = Number(p.count);
      return {
        name: p.error ? t('privacy.partFailed', { part, error: p.error }) : t('privacy.partLine', { part, outcome: known.kind === 'export' ? t('privacy.exported', { count }) : t('privacy.removed', { count }) }),
        state: p.error ? 'failed' as const : 'succeeded' as const,
      };
    }),
    ...(data.error ? { error: { code: 'studio.privacy.incomplete', message: data.error } } : {}),
  };
  const when = formatRelative(data.createdAt);
  const asked = !data.requestedBy ? t('privacy.asked', { when })
    : t('privacy.askedBy', { when, who: data.requestedBy === systemRequester ? t('privacy.bySystem') : personOf(data.requestedBy) ?? t('privacy.account', { id: userOfSubject(data.requestedBy) ?? data.requestedBy }) });
  const lacks = notIncluded((download.data ?? (followed?.state === 'succeeded' ? followed : undefined))?.export);
  return (
    <li className={styles.item}>
      <OperationCard title={title} operation={operation} />
      <Caption1 className={styles.muted}>
        {asked}{data.completedAt ? ` · ${t('privacy.ended', { when: formatRelative(data.completedAt) })}` : ''}
      </Caption1>
      {data.state === 'failed' && <Text>{t('privacy.retried')}</Text>}
      {request.error && <ErrorState error={request.error} onRetry={() => void request.refetch()} compact />}
      {download.error && <ErrorState error={download.error} onRetry={() => download.mutate()} compact />}
      <div className={styles.row}>
        {done && known.kind === 'export' && <Button appearance="primary" icon={<ArrowDownloadRegular />} disabled={download.isPending} onClick={() => download.mutate()}>{t('privacy.download')}</Button>}
        {data.state === 'failed' && <Button icon={<ArrowClockwiseRegular />} disabled={request.isFetching} onClick={() => void request.refetch()}>{t('privacy.checkAgain')}</Button>}
        {onForget && (done || data.state === 'failed') && <Button appearance="subtle" icon={<DismissRegular />} aria-label={t('privacy.forgetNamed', { title })} onClick={() => onForget(known.id)}>{t('privacy.forget')}</Button>}
      </div>
      {lacks.length > 0 && (
        <div className={styles.item}>
          <Text weight="semibold">{t('privacy.lacks')}</Text>
          <ul className={styles.goes} aria-label={t('privacy.lacksNamed', { title })}>
            {lacks.map((sentence) => <li key={sentence}><Text>{sentence}</Text></li>)}
          </ul>
        </div>
      )}
    </li>
  );
}

export default function PrivacyPage({ workspace }: { workspace: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const notify = useNotify();
  const client = useQueryClient();
  const members = useQuery({
    queryKey: key(workspace, 'members', 'list'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/members', { signal, params: { path: { workspace }, query: { limit: 200 } } })).data!,
  });
  const [who, setWho] = useState('');
  const [identifier, setIdentifier] = useState('');
  const [subjectError, setSubjectError] = useState<string | undefined>(undefined);
  const [deleting, setDeleting] = useState(false);
  // Whose requests are listed: everyone's, a member's, or a visitor's by their identifier.
  const [shown, setShown] = useState('');
  const [shownIdentifier, setShownIdentifier] = useState('');
  // The names of the people asked for here: a deletion takes the person out of the members, and their request keeps its name meanwhile.
  const [named, setNamed] = useState<Readonly<Record<string, string>>>({});
  const [known, setKnown] = useState<KnownRequest[]>(() => knownRequests(workspace));

  const people = members.data?.items ?? [];
  const member = people.find((m) => m.person.id === who);
  const typed = identifier.trim();
  const problem = who === visitor ? subjectProblem(typed) : undefined;
  const subject = who === visitor ? typed : member ? subjectOfMember(member.person.id) : '';
  const name = who === visitor ? typed : member?.person.name ?? '';
  const ready = subject !== '' && problem === undefined;
  const personOf = (s: string) => people.find((m) => subjectOfMember(m.person.id) === s)?.person.name ?? named[s];

  // Undefined while a visitor is chosen and their identifier is not one yet: nothing is listed until it is.
  const shownTyped = shownIdentifier.trim();
  const shownSubject = shown === visitor ? (subjectProblem(shownTyped) === undefined ? shownTyped : undefined) : shown === '' ? '' : subjectOfMember(shown);
  const listKey = key(workspace, 'operations', 'privacy', 'list');
  const list = useInfiniteQuery({
    queryKey: [...listKey, shownSubject ?? ''],
    enabled: shownSubject !== undefined,
    initialPageParam: undefined as string | undefined,
    queryFn: async ({ signal, pageParam }) => (await api.GET('/api/v1/workspaces/{workspace}/privacy/requests', {
      signal, params: { path: { workspace }, query: { limit: privacyList.pageSize, ...(shownSubject ? { subject: shownSubject } : {}), ...(pageParam ? { cursor: pageParam } : {}) } },
    })).data!,
    getNextPageParam: (last) => last.nextCursor ?? undefined,
    staleTime: 0,
  });
  const listsNone = listsNoRequests(list.error);
  const requests = list.data?.pages.flatMap((p) => p.items);
  // The server lists the requests: what this browser remembered of them is dropped.
  useEffect(() => {
    if (list.isSuccess) forgetKnownRequests(workspace);
  }, [list.isSuccess, workspace]);

  const ask = useMutation({
    mutationFn: async (kind: PrivacyKind) => (await api.POST('/api/v1/workspaces/{workspace}/privacy/requests', { params: { path: { workspace } }, body: { subject, kind } })).data!,
    onMutate: () => setSubjectError(undefined),
    onSuccess: (made, kind) => {
      const person = member && who !== visitor ? member.person.name : undefined;
      if (listsNone) setKnown(rememberRequest(workspace, { id: made.id, kind, subject: made.subject, ...(person ? { name: person } : {}) }));
      else {
        if (person) setNamed((n) => ({ ...n, [made.subject]: person }));
        // The new request is the list's first: everyone's requests are shown again, read from the server.
        setShown('');
        void client.invalidateQueries({ queryKey: listKey });
      }
      notify.success(t(kind === 'export' ? 'privacy.started.export' : 'privacy.started.delete', { name }));
      setWho('');
      setIdentifier('');
    },
    onError: (e) => {
      const placed = fieldProblems(e).find((p) => p.field === 'subject');
      if (placed) setSubjectError(placed.message);
    },
  });
  const shownProblem = subjectError ?? (who === visitor && typed !== '' && (problem === 'space' || problem === 'long') ? t(`privacy.visitorInvalid.${problem}`) : undefined);

  return (
    <div className={styles.grid}>
      <Card className={styles.card} role="region" aria-label={t('privacy.title')}>
        <Subtitle2 as="h2">{t('privacy.title')}</Subtitle2>
        <Text>{t('privacy.intro')}</Text>
        {members.error ? <ErrorState error={members.error} onRetry={() => void members.refetch()} compact /> : (
          <Field label={t('privacy.who')} {...(who !== visitor && subjectError ? { validationState: 'error' as const, validationMessage: subjectError } : {})}>
            <Select value={who} onChange={(_, d) => { setWho(d.value); setSubjectError(undefined); }}>
              <option value="">{t('privacy.choose')}</option>
              {people.map((m) => <option key={m.person.id} value={m.person.id}>{t('privacy.member', { name: m.person.name, email: m.person.email })}</option>)}
              <option value={visitor}>{t('privacy.visitor')}</option>
            </Select>
          </Field>
        )}
        {who === visitor && (
          <Field label={t('privacy.visitorId')} hint={t('privacy.visitorHint')} {...(shownProblem ? { validationState: 'error' as const, validationMessage: shownProblem } : {})}>
            <Input value={identifier} onChange={(_, d) => { setIdentifier(d.value); setSubjectError(undefined); }} spellCheck={false} autoComplete="off" />
          </Field>
        )}
        <div className={styles.row}>
          <Button appearance="primary" icon={<ArrowDownloadRegular />} disabled={!ready || ask.isPending} onClick={() => ask.mutate('export')}>{t('privacy.export')}</Button>
          <Button icon={<DeleteRegular />} disabled={!ready || ask.isPending} onClick={() => setDeleting(true)}>{t('privacy.delete')}</Button>
        </div>
        {ask.error && !subjectError && <ErrorState error={ask.error} compact />}
      </Card>
      <Card className={styles.card} role="region" aria-label={t('privacy.requests')}>
        <Subtitle2 as="h2">{t('privacy.requests')}</Subtitle2>
        {listsNone ? (
          <>
            {known.length === 0 ? <Text className={styles.muted}>{t('privacy.noRequestsHere')}</Text> : (
              <ul className={styles.list} aria-label={t('privacy.requests')}>
                {known.map((r) => <Request key={r.id} workspace={workspace} known={r} personOf={personOf} onForget={(id) => setKnown(forgetRequest(workspace, id))} />)}
              </ul>
            )}
            <Caption1 className={styles.muted}>{t('privacy.requestsNote')}</Caption1>
          </>
        ) : (
          <>
            <Field label={t('privacy.shown')}>
              <Select value={shown} onChange={(_, d) => setShown(d.value)}>
                <option value="">{t('privacy.everyone')}</option>
                {people.map((m) => <option key={m.person.id} value={m.person.id}>{t('privacy.member', { name: m.person.name, email: m.person.email })}</option>)}
                <option value={visitor}>{t('privacy.visitor')}</option>
              </Select>
            </Field>
            {shown === visitor && (
              <Field label={t('privacy.shownVisitorId')} hint={t('privacy.visitorHint')}>
                <Input value={shownIdentifier} onChange={(_, d) => setShownIdentifier(d.value)} spellCheck={false} autoComplete="off" />
              </Field>
            )}
            {list.error ? <ErrorState error={list.error} onRetry={() => void list.refetch()} compact />
              : shownSubject === undefined ? null
                : requests === undefined ? <SkeletonBlock lines={3} label={t('app.loading')} />
                  : requests.length === 0 ? <Text className={styles.muted}>{t(shown === '' ? 'privacy.noRequests' : 'privacy.noneForPerson')}</Text> : (
                    <ul className={styles.list} aria-label={t('privacy.requests')}>
                      {requests.map((r) => (
                        <Request key={r.id} workspace={workspace} listed={r} personOf={personOf}
                          known={{ id: r.id, kind: r.kind === 'delete' ? 'delete' : 'export', subject: r.subject }} />
                      ))}
                    </ul>
                  )}
            {list.hasNextPage && shownSubject !== undefined && (
              <span><Button disabled={list.isFetchingNextPage} onClick={() => void list.fetchNextPage()}>{t('table.showMore')}</Button></span>
            )}
          </>
        )}
      </Card>
      <TypeToConfirmDialog open={deleting} expected={name} title={t('privacy.deleteTitle', { name })} confirmLabel={t('privacy.delete')}
        onClose={() => setDeleting(false)} onConfirm={() => ask.mutateAsync('delete')}>
        <Text>{t('privacy.deleteBody')}</Text>
        <ul className={styles.goes}>
          {(['sessions', 'memory', 'inbox', 'access'] as const).map((k) => <li key={k}><Text>{t(`privacy.goes.${k}`)}</Text></li>)}
        </ul>
      </TypeToConfirmDialog>
    </div>
  );
}
