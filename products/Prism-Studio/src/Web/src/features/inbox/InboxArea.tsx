// The inbox (design 12, section 6.7): whatever waits for a person, decided in one place. A split view: the list (assigned to me, to my
// groups, all I may see; by app and kind) and the selected item. A tool's approval shows its arguments as a table and as JSON, why it
// waits, who else may decide and when it expires: Approve, Reject with a reason, or Approve with changes from the tool's schema. A question
// is answered by its form. Items of one tool are decided together. J and K move, A approves, R rejects. A decision is optimistic and leaves
// the list; one made meanwhile by someone else is said as such, not as an error. The list follows the inbox's event stream.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { CheckmarkRegular, DismissRegular, EditRegular, MailInboxRegular } from '@fluentui/react-icons';
import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink } from 'react-router';
import { api, buildRequest } from '@/api/client';
import { key } from '@/api/keys';
import type { InboxEntry } from '@/api/pending';
import { isApiError } from '@/api/problems';
import { openStream } from '@/api/sse';
import { announce } from '@/lib/announce';
import { useCommands } from '@/lib/commands';
import { formatRelative } from '@/lib/format';
import { useRequiredWorkspace, useSignedIn } from '@/lib/session';
import { useUrlState } from '@/lib/urlState';
import { BulkBar } from '@/ui/BulkBar';
import { CodeBlock } from '@/ui/CodeBlock';
import { FormDialog } from '@/ui/Dialogs';
import { Page } from '@/ui/Page';
import { Badge, Button, Caption1, Checkbox, Field, Input, makeStyles, Select, Subtitle2, Switch, Text, Textarea, tokens } from '@/ui/primitives';
import { SplitView } from '@/ui/SplitView';
import { EmptyState, ErrorState, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({
  filters: { display: 'flex', gap: tokens.spacingHorizontalS, flexWrap: 'wrap', marginBlockEnd: tokens.spacingVerticalS },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: '2px' },
  item: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'start', padding: tokens.spacingHorizontalS, borderRadius: tokens.borderRadiusMedium, cursor: 'pointer' },
  selected: { backgroundColor: tokens.colorNeutralBackground1Selected },
  itemText: { display: 'grid', minWidth: 0, flexGrow: 1, textAlign: 'start', background: 'none', border: 'none', padding: 0, cursor: 'pointer', color: 'inherit', font: 'inherit' },
  muted: { color: tokens.colorNeutralForeground3 },
  detail: { display: 'grid', gap: tokens.spacingVerticalM, alignContent: 'start' },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  table: { borderCollapse: 'collapse', width: '100%', '& th, & td': { textAlign: 'start', padding: `${tokens.spacingVerticalXXS} ${tokens.spacingHorizontalS}`, borderBottom: `1px solid ${tokens.colorNeutralStroke2}`, verticalAlign: 'top' } },
  facts: { display: 'grid', gridTemplateColumns: 'max-content 1fr', gap: `${tokens.spacingVerticalXXS} ${tokens.spacingHorizontalM}`, margin: 0 },
});

type Audience = 'all' | 'mine' | 'groups';

const shown = (v: unknown) => (typeof v === 'string' ? v : JSON.stringify(v));

interface FieldSpec { name: string; title: string; type: string; enum?: unknown[]; required: boolean }

/** The fields of an object schema, for the forms of changed arguments and of answers. Anything else is edited as JSON. */
export function fieldsOf(schema: Record<string, unknown> | undefined): FieldSpec[] | null {
  if (!schema || schema.type !== 'object' || typeof schema.properties !== 'object' || schema.properties === null) return null;
  const required = new Set(Array.isArray(schema.required) ? schema.required.map(String) : []);
  return Object.entries(schema.properties as Record<string, Record<string, unknown>>).map(([name, p]) => ({
    name, title: typeof p.title === 'string' ? p.title : name, type: typeof p.type === 'string' ? p.type : 'string',
    ...(Array.isArray(p.enum) ? { enum: p.enum } : {}), required: required.has(name),
  }));
}

function ValuesForm({ schema, value, onChange }: { schema: Record<string, unknown> | undefined; value: Record<string, unknown>; onChange: (v: Record<string, unknown>) => void }) {
  const { t } = useTranslation();
  const fields = fieldsOf(schema);
  const [json, setJson] = useState(() => JSON.stringify(value, null, 2));
  if (!fields) {
    return (
      <Field label={t('inbox.json')}>
        <Textarea value={json} rows={8} onChange={(_, d) => { setJson(d.value); try { onChange(JSON.parse(d.value) as Record<string, unknown>); } catch { /* kept until valid */ } }} />
      </Field>
    );
  }
  return (
    <>
      {fields.map((f) => (
        <Field key={f.name} label={f.title} required={f.required}>
          {f.enum ? (
            <Select value={shown(value[f.name] ?? '')} onChange={(_, d) => onChange({ ...value, [f.name]: d.value })}>
              {f.enum.map((o) => <option key={String(o)} value={String(o)}>{String(o)}</option>)}
            </Select>
          ) : f.type === 'boolean' ? (
            <Switch checked={value[f.name] === true} onChange={(_, d) => onChange({ ...value, [f.name]: d.checked })} />
          ) : (
            <Input type={f.type === 'number' || f.type === 'integer' ? 'number' : 'text'} value={value[f.name] === undefined ? '' : shown(value[f.name])}
              onChange={(_, d) => onChange({ ...value, [f.name]: f.type === 'number' || f.type === 'integer' ? (d.value === '' ? undefined : Number(d.value)) : d.value })} />
          )}
        </Field>
      ))}
    </>
  );
}

function Detail({ item, onDecide, onAnswer, onReject }: {
  item: InboxEntry;
  onDecide: (item: InboxEntry, decision: 'approve' | 'approve_with_modification', modified?: Record<string, unknown>) => void;
  onAnswer: (item: InboxEntry, values: Record<string, unknown>) => Promise<void>;
  onReject: (item: InboxEntry) => void;
}) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [raw, setRaw] = useState(false);
  const [changing, setChanging] = useState(false);
  const [changed, setChanged] = useState<Record<string, unknown>>(item.request?.arguments ?? {});
  const [answer, setAnswer] = useState<Record<string, unknown>>({});
  const ws = useRequiredWorkspace().slug;
  const req = item.request ?? {};
  const decided = (item.decidedBy ?? []).length > 0 && item.canDecide === false;
  const args = req.arguments ?? {};
  return (
    <section className={styles.detail} aria-label={item.title ?? item.id}>
      <Subtitle2 as="h2">{item.title ?? item.id}</Subtitle2>
      <dl className={styles.facts}>
        {item.app && <><dt><Caption1>{t('inbox.app')}</Caption1></dt><dd style={{ margin: 0 }}>{item.app}</dd></>}
        <dt><Caption1>{t('inbox.run')}</Caption1></dt><dd style={{ margin: 0 }}><RouterLink to={`/w/${ws}/runs/${item.runId}`}>{item.runId}</RouterLink></dd>
        {req.tool && <><dt><Caption1>{t('inbox.tool')}</Caption1></dt><dd style={{ margin: 0 }}>{req.tool} {req.risk && <Badge appearance="tint" color={req.risk === 'Destructive' ? 'danger' : req.risk === 'StateChanging' ? 'warning' : 'informative'}>{t(`inbox.risk.${req.risk === 'Destructive' ? 'destructive' : req.risk === 'StateChanging' ? 'stateChanging' : 'readOnly'}`)}</Badge>}</dd></>}
        {item.policy && <><dt><Caption1>{t('inbox.why')}</Caption1></dt><dd style={{ margin: 0 }}>{item.policy}</dd></>}
        {item.assignees && item.assignees.length > 0 && <><dt><Caption1>{t('inbox.who')}</Caption1></dt><dd style={{ margin: 0 }}>{item.assignees.join(', ')}</dd></>}
        {item.expiresAt && <><dt><Caption1>{t('inbox.expires')}</Caption1></dt><dd style={{ margin: 0 }}>{formatRelative(item.expiresAt)}{item.onExpiry ? ` · ${t('inbox.onExpiry', { action: item.onExpiry })}` : ''}</dd></>}
      </dl>
      {req.details && <Text>{req.details}</Text>}
      {Object.keys(args).length > 0 && (
        <div>
          <div className={styles.row}>
            <Text weight="semibold">{t('inbox.arguments')}</Text>
            <Switch checked={raw} onChange={(_, d) => setRaw(d.checked)} label={t('inbox.showJson')} />
          </div>
          {raw ? <CodeBlock code={JSON.stringify(args, null, 2)} language="json" /> : (
            <table className={styles.table} aria-label={t('inbox.arguments')}>
              <tbody>{Object.entries(args).map(([k, v]) => <tr key={k}><th scope="row">{k}</th><td>{shown(v)}</td></tr>)}</tbody>
            </table>
          )}
        </div>
      )}
      {decided ? (
        <Text>{t('inbox.decidedBy', { people: (item.decidedBy ?? []).map((d) => `${d.name} (${d.decision})`).join(', ') })}</Text>
      ) : item.kind === 'question' ? (
        <form className={styles.detail} onSubmit={(e) => { e.preventDefault(); void onAnswer(item, answer); }}>
          {req.prompt && <Text>{req.prompt}</Text>}
          <ValuesForm schema={req.schema} value={answer} onChange={setAnswer} />
          <span><Button type="submit" appearance="primary" disabled={item.canDecide === false}>{t('inbox.answer')}</Button></span>
        </form>
      ) : (
        <div className={styles.row}>
          <Button appearance="primary" icon={<CheckmarkRegular />} disabled={item.canDecide === false} onClick={() => onDecide(item, 'approve')}>{t('inbox.approve')}</Button>
          <Button icon={<DismissRegular />} disabled={item.canDecide === false} onClick={() => onReject(item)}>{t('inbox.reject')}</Button>
          {req.allowModification && <Button icon={<EditRegular />} disabled={item.canDecide === false} onClick={() => { setChanged(args); setChanging(true); }}>{t('inbox.approveWithChanges')}</Button>}
        </div>
      )}
      {item.canDecide === false && !decided && <Caption1>{t('inbox.cannotDecide')}</Caption1>}
      <FormDialog open={changing} title={t('inbox.changeTitle')} submitLabel={t('inbox.approve')} onClose={() => setChanging(false)}
        onSubmit={async () => { onDecide(item, 'approve_with_modification', changed); }}>
        <ValuesForm schema={req.schema} value={changed} onChange={setChanged} />
      </FormDialog>
    </section>
  );
}

export default function InboxArea() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const workspace = useRequiredWorkspace();
  const me = useSignedIn();
  const ws = workspace.slug;
  const listKey = key(ws, 'inbox', 'list');
  const [audience, setAudience] = useUrlState('for', 'all');
  const [app, setApp] = useUrlState('app');
  const [kind, setKind] = useUrlState('kind');
  const [selectedId, setSelectedId] = useUrlState('item');
  const [checked, setChecked] = useState<Set<string>>(new Set());
  const [rejecting, setRejecting] = useState<InboxEntry[] | null>(null);
  const [reason, setReason] = useState('');
  const inbox = useQuery({
    queryKey: listKey,
    queryFn: async ({ signal }) => ((await api.GET('/api/v1/workspaces/{workspace}/inbox', { signal, params: { path: { workspace: ws } } })).data!.items) as unknown as InboxEntry[],
  });

  // The inbox's event stream: an item added or removed elsewhere reads the list again.
  useEffect(() => {
    const stream = openStream<{ id?: string }>(() => buildRequest(`/api/v1/workspaces/${encodeURIComponent(ws)}/inbox/events`, { headers: { Accept: 'text/event-stream' } }), {
      onEvent: (e) => { if (e.event.startsWith('inbox.')) void client.invalidateQueries({ queryKey: listKey }); },
    }, { endsOn: () => false });
    return () => stream.close();
  // listKey is derived from ws.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [client, ws]);

  const all = useMemo(() => inbox.data ?? [], [inbox.data]);
  const items = useMemo(() => all.filter((i) => {
    if (app && i.app !== app) return false;
    if (kind && i.kind !== kind) return false;
    if ((audience as Audience) === 'mine') return (i.assignees ?? []).includes(`user:${me?.id ?? ''}`);
    if ((audience as Audience) === 'groups') return (i.assignees ?? []).some((a) => a.startsWith('group:'));
    return true;
  }), [all, app, kind, audience, me?.id]);
  const selected = items.find((i) => i.id === selectedId) ?? items[0];
  const apps = [...new Set(all.map((i) => i.app).filter((a): a is string => !!a))];
  const kinds = [...new Set(all.map((i) => i.kind))];
  const checkedItems = items.filter((i) => checked.has(i.id));
  const oneTool = checkedItems.length > 0 && new Set(checkedItems.map((i) => i.request?.tool)).size === 1 && checkedItems.every((i) => i.kind === 'toolApproval');

  const remove = (ids: readonly string[]) => client.setQueryData<InboxEntry[]>(listKey, (list) => list?.filter((i) => !ids.includes(i.id)));
  const next = (after: InboxEntry) => {
    const at = items.findIndex((i) => i.id === after.id);
    const following = items[at + 1] ?? items[at - 1];
    setSelectedId(following && following.id !== after.id ? following.id : '');
  };

  const decide = useMutation({
    mutationFn: async ({ item, decision, comment, modified }: { item: InboxEntry; decision: 'approve' | 'reject' | 'approve_with_modification'; comment?: string; modified?: Record<string, unknown> }) => {
      await api.POST('/api/v1/workspaces/{workspace}/inbox/{id}/decision', {
        params: { path: { workspace: ws, id: item.id } }, body: { decision, ...(comment ? { comment } : {}), ...(modified ? { modified } : {}) },
      });
    },
    onMutate: ({ item, decision }) => {
      const before = client.getQueryData<InboxEntry[]>(listKey);
      next(item);
      remove([item.id]);
      announce(t(decision === 'reject' ? 'inbox.rejected' : 'inbox.approved', { title: item.title ?? item.id }));
      return { before };
    },
    onError: (error, { item }, context) => {
      if (isApiError(error, 'studio.inbox.already_decided')) {
        // Someone else was first: said as such; the item stays out of the list.
        notify.info(t('inbox.alreadyDecided', { person: error.problem.details?.person ?? t('inbox.someone'), title: item.title ?? item.id }));
        return;
      }
      if (context?.before) client.setQueryData(listKey, context.before);
      notify.error(error);
    },
  });

  const answer = async (item: InboxEntry, values: Record<string, unknown>) => {
    next(item);
    remove([item.id]);
    try {
      await api.POST('/api/v1/workspaces/{workspace}/inbox/{id}/answer', { params: { path: { workspace: ws, id: item.id } }, body: { values } });
      announce(t('inbox.answered'));
    } catch (error) {
      if (isApiError(error, 'studio.inbox.already_decided')) notify.info(t('inbox.alreadyDecided', { person: error.problem.details?.person ?? t('inbox.someone'), title: item.title ?? item.id }));
      else { void client.invalidateQueries({ queryKey: listKey }); notify.error(error); }
    }
  };

  const move = (by: number) => {
    if (items.length === 0) return;
    const at = Math.max(0, items.findIndex((i) => i.id === selected?.id));
    setSelectedId(items[Math.min(items.length - 1, Math.max(0, at + by))]!.id);
  };
  const decidable = selected !== undefined && selected.canDecide !== false && selected.kind !== 'question';
  useCommands([
    { id: 'inbox-next', title: t('inbox.next'), shortcut: 'j', group: 'screen', run: () => move(1) },
    { id: 'inbox-previous', title: t('inbox.previous'), shortcut: 'k', group: 'screen', run: () => move(-1) },
    { id: 'inbox-approve', title: t('inbox.approve'), shortcut: 'a', group: 'screen', when: () => !!decidable, run: () => { if (selected) decide.mutate({ item: selected, decision: 'approve' }); } },
    { id: 'inbox-reject', title: t('inbox.reject'), shortcut: 'r', group: 'screen', when: () => !!decidable, run: () => { if (selected) { setReason(''); setRejecting([selected]); } } },
  ]);

  const list = (
    <div>
      <div className={styles.filters}>
        <Select aria-label={t('inbox.audience')} value={audience} onChange={(_, d) => setAudience(d.value)}>
          <option value="all">{t('inbox.for.all')}</option>
          <option value="mine">{t('inbox.for.mine')}</option>
          <option value="groups">{t('inbox.for.groups')}</option>
        </Select>
        <Select aria-label={t('inbox.byApp')} value={app} onChange={(_, d) => setApp(d.value)}>
          <option value="">{t('inbox.anyApp')}</option>
          {apps.map((a) => <option key={a} value={a}>{a}</option>)}
        </Select>
        <Select aria-label={t('inbox.byKind')} value={kind} onChange={(_, d) => setKind(d.value)}>
          <option value="">{t('inbox.anyKind')}</option>
          {kinds.map((k) => <option key={k} value={k}>{t(`inbox.kind.${k === 'toolApproval' || k === 'stepApproval' || k === 'question' ? k : 'other'}`)}</option>)}
        </Select>
      </div>
      {checkedItems.length > 0 && (
        <BulkBar count={checkedItems.length} onClear={() => setChecked(new Set())}>
          <Button size="small" disabled={!oneTool} onClick={() => { checkedItems.forEach((item) => decide.mutate({ item, decision: 'approve' })); setChecked(new Set()); }}>{t('inbox.approveAll')}</Button>
          <Button size="small" disabled={!oneTool} onClick={() => { setReason(''); setRejecting(checkedItems); }}>{t('inbox.rejectAll')}</Button>
          {!oneTool && <Caption1>{t('inbox.oneToolOnly')}</Caption1>}
        </BulkBar>
      )}
      {inbox.isPending ? <SkeletonRows rows={4} label={t('app.loading')} /> : inbox.error ? <ErrorState error={inbox.error} onRetry={() => void inbox.refetch()} /> : items.length === 0 ? (
        <EmptyState icon={MailInboxRegular} title={t('area.inbox.firstUse')} body={t('area.inbox.intro')} compact />
      ) : (
        <ul className={styles.list} aria-label={t('inbox.items')}>
          {items.map((i) => (
            <li key={i.id} className={`${styles.item} ${i.id === selected?.id ? styles.selected : ''}`} aria-current={i.id === selected?.id ? 'true' : undefined}>
              {i.kind === 'toolApproval' && (
                <Checkbox checked={checked.has(i.id)} aria-label={t('inbox.select', { title: i.title ?? i.id })}
                  onChange={(_, d) => setChecked((s) => { const n = new Set(s); if (d.checked === true) n.add(i.id); else n.delete(i.id); return n; })} />
              )}
              <button type="button" className={styles.itemText} onClick={() => setSelectedId(i.id)}>
                <Text weight="semibold">{i.title ?? i.id}</Text>
                <Caption1 className={styles.muted}>{[i.app, t(`inbox.kind.${i.kind === 'toolApproval' || i.kind === 'stepApproval' || i.kind === 'question' ? i.kind : 'other'}`), i.raisedAt ? formatRelative(i.raisedAt) : ''].filter(Boolean).join(' · ')}</Caption1>
              </button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );

  return (
    <Page title={t('area.inbox.title')} flush>
      <SplitView sizeKey="inbox" list={list}
        detail={selected ? <Detail key={selected.id} item={selected} onAnswer={answer} onReject={(item) => { setReason(''); setRejecting([item]); }}
          onDecide={(item, decision, modified) => decide.mutate({ item, decision, ...(modified ? { modified } : {}) })} /> : null} />
      <FormDialog open={rejecting !== null} title={rejecting && rejecting.length > 1 ? t('inbox.rejectManyTitle', { count: rejecting.length }) : t('inbox.rejectTitle')}
        submitLabel={t('inbox.reject')} submitDisabled={reason.trim() === ''} onClose={() => setRejecting(null)}
        onSubmit={async () => {
          for (const item of rejecting ?? []) decide.mutate({ item, decision: 'reject', comment: reason.trim() });
          setChecked(new Set());
        }}>
        <Field label={t('inbox.reason')} required><Textarea value={reason} onChange={(_, d) => setReason(d.value)} /></Field>
      </FormDialog>
    </Page>
  );
}
