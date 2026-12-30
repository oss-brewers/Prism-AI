// An MCP server's registration (design 12, section 6.9; STU-CAT-4, STU-CAT-10): registered at an address with the headers its requests carry,
// each from a secret or tool credential of the workspace or from a value typed once, kept as a secret and never read back; the risk of a tool
// the registration does not classify, risks by tool, and the tools offered. Its page shows and changes the registration (a PUT replaces it: a
// header left out is dropped, the accepted tools stay accepted), switches it on or off (undone from the toast), and deletes it after a
// confirmation that says what stops working; a live version that pins it keeps it. A member reads it; an administrator changes it.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AddRegular, ArrowLeftRegular, DeleteRegular, DismissRegular } from '@fluentui/react-icons';
import { useRef, useState, type MutableRefObject } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, useNavigate, useParams } from 'react-router';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { asMcpServer, type McpServer, type McpServerBody } from '@/api/mcp';
import { isApiError } from '@/api/problems';
import { asToolCredential, type Risk } from '@/api/tools';
import { formatRelative } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { fieldProblems } from '@/forms/serverErrors';
import { ConfirmDialog, FormDialog } from '@/ui/Dialogs';
import {
  Badge, Button, Caption1, Card, Checkbox, Field, Input, makeStyles, MessageBar, MessageBarBody, Select, Subtitle2, Switch, Text, tokens, Tooltip,
} from '@/ui/primitives';
import { ErrorState, SkeletonBlock } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(360px, 1fr))', alignItems: 'start' },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  head: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap' },
  grow: { flexGrow: 1 },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  muted: { color: tokens.colorNeutralForeground3 },
  back: { display: 'inline-flex', gap: tokens.spacingHorizontalXS, alignItems: 'center', marginBlockEnd: tokens.spacingVerticalM },
  actions: { display: 'flex', gap: tokens.spacingHorizontalS, justifyContent: 'end' },
  fieldset: { border: 0, padding: 0, margin: 0, display: 'grid', gap: tokens.spacingVerticalS },
  table: { borderCollapse: 'collapse', width: '100%', '& th, & td': { textAlign: 'start', padding: `${tokens.spacingVerticalXXS} ${tokens.spacingHorizontalS}`, borderBottom: `1px solid ${tokens.colorNeutralStroke2}`, verticalAlign: 'middle' } },
});

const risks = ['ReadOnly', 'StateChanging', 'Destructive'] as const;
const riskKey = (r: string) => (r === 'Destructive' ? 'destructive' : r === 'StateChanging' ? 'stateChanging' : 'readOnly');
// The server's rules (McpServerService): a slug Prism-Agents offers tools under, and a header's name.
const slugRule = /^[a-z][a-z0-9_]{0,31}$/;
const isSlug = (s: string) => slugRule.test(s) && !s.includes('__') && !s.endsWith('_');
const headerRule = /^[A-Za-z0-9][A-Za-z0-9-]{0,99}$/;

function isWebAddress(text: string): boolean {
  try {
    const url = new URL(text);
    return (url.protocol === 'http:' || url.protocol === 'https:') && url.username === '' && url.password === '';
  } catch {
    return false;
  }
}

/** A header of the form: kept as the secret it names, from a secret or credential chosen, or from a value typed (read from its field once). */
interface HeaderRow { id: number; header: string; mode: 'kept' | 'secret' | 'value'; secret: string; was?: string }

interface Registration { name: string; slug: string; url: string; defaultRisk: Risk; rows: HeaderRow[]; toolRisks: Record<string, Risk>; allowedTools: string[] | null }

let nextRow = 0;
const rowsOf = (headers: Record<string, string>): HeaderRow[] =>
  Object.entries(headers).map(([header, secret]) => ({ id: ++nextRow, header, mode: 'kept', secret, was: secret }));

function registrationOf(server: McpServer): Registration {
  return {
    name: server.name, slug: server.slug, url: server.url, defaultRisk: server.defaultRisk, rows: rowsOf(server.headers), toolRisks: { ...server.toolRisks },
    allowedTools: server.allowedTools ? [...server.allowedTools] : null,
  };
}

const blank = (): Registration => ({ name: '', slug: '', url: '', defaultRisk: 'StateChanging', rows: [], toolRisks: {}, allowedTools: null });

/** The registration's body, its header values read once from their fields, or the problems by field that keep it from being sent. */
interface Words { headerRule: string; headerTwice: string; chooseSecret: string; typeValue: string; nameRequired: string; urlRule: string; slugRule: string }

function useWords(): Words {
  const { t } = useTranslation();
  return {
    headerRule: t('catalogue.mcp.form.headerRule'), headerTwice: t('catalogue.mcp.form.headerTwice'), chooseSecret: t('catalogue.mcp.form.chooseSecret'),
    typeValue: t('catalogue.mcp.form.typeValue'), nameRequired: t('catalogue.mcp.form.nameRequired'), urlRule: t('catalogue.mcp.form.urlRule'), slugRule: t('catalogue.mcp.form.slugRule'),
  };
}

function collect(form: Registration, values: Record<number, HTMLInputElement | null>, words: Words): { body: McpServerBody; problems: Record<string, string> } {
  const problems: Record<string, string> = {};
  const headers: Record<string, string> = {};
  const headerValues: Record<string, string> = {};
  const seen = new Set<string>();
  for (const row of form.rows) {
    const name = row.header.trim();
    if (!headerRule.test(name)) { problems[`row${row.id}`] = words.headerRule; continue; }
    if (seen.has(name.toLowerCase())) { problems[`row${row.id}`] = words.headerTwice; continue; }
    seen.add(name.toLowerCase());
    const typed = values[row.id]?.value ?? '';
    if (row.mode === 'value' && typed) headerValues[name] = typed;
    else if (row.mode === 'value' && row.was) headers[name] = row.was;
    else if (row.mode === 'value') problems[`row${row.id}`] = words.typeValue;
    else if (row.mode === 'kept' && row.was) headers[name] = row.was;
    else if (row.secret) headers[name] = row.secret;
    else problems[`row${row.id}`] = words.chooseSecret;
  }
  return {
    problems,
    body: {
      name: form.name.trim(), url: form.url.trim(), defaultRisk: form.defaultRisk, headers, ...(Object.keys(headerValues).length > 0 ? { headerValues } : {}),
      toolRisks: form.toolRisks, allowedTools: form.allowedTools,
    },
  };
}

/** The names a header may take its value from: the workspace's secrets and tool credentials. */
function useSecretNames(enabled: boolean): string[] {
  const ws = useRequiredWorkspace().slug;
  const secrets = useQuery({
    queryKey: key(ws, 'secrets', 'list'), enabled,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/secrets', { signal, params: { path: { workspace: ws } } })).data!,
  });
  const credentials = useQuery({
    queryKey: key(ws, 'tools', 'credentials'), enabled,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/tool-credentials', { signal, params: { path: { workspace: ws } } })).data!.items.map(asToolCredential),
  });
  return [...new Set([...(secrets.data ?? []).map((s) => s.name), ...(credentials.data ?? []).map((c) => c.name)])].sort();
}

function HeadersEditor({ rows, onChange, values, problems, secrets, disabled }: {
  rows: HeaderRow[]; onChange: (rows: HeaderRow[]) => void; values: MutableRefObject<Record<number, HTMLInputElement | null>>;
  problems: Record<string, string>; secrets: readonly string[]; disabled: boolean;
}) {
  const { t } = useTranslation();
  const styles = useStyles();
  const set = (id: number, next: Partial<HeaderRow>) => onChange(rows.map((r) => (r.id === id ? { ...r, ...next } : r)));
  return (
    <fieldset className={styles.fieldset}>
      <legend><Text weight="semibold">{t('catalogue.mcp.form.headers')}</Text></legend>
      <Caption1 className={styles.muted}>{t('catalogue.mcp.form.headersHint')}</Caption1>
      {rows.length === 0 && <Caption1>{t('catalogue.mcp.form.noHeaders')}</Caption1>}
      <ul className={styles.list}>
        {rows.map((row) => (
          <li key={row.id}>
            <div className={styles.row} role="group" aria-label={row.header || t('catalogue.mcp.form.newHeader')}>
              <Field label={t('catalogue.mcp.form.headerName')} validationMessage={problems[`row${row.id}`] ?? null}>
                <Input value={row.header} disabled={disabled} placeholder={t('catalogue.mcp.form.headerExample')} onChange={(_, d) => set(row.id, { header: d.value })} />
              </Field>
              <Field label={t('catalogue.mcp.form.from')}>
                <Select value={row.mode} disabled={disabled} onChange={(_, d) => set(row.id, { mode: d.value as HeaderRow['mode'] })}>
                  {row.was && <option value="kept">{t('catalogue.mcp.form.kept', { secret: row.was })}</option>}
                  <option value="value">{row.was ? t('catalogue.mcp.form.replaceValue') : t('catalogue.mcp.form.typeAValue')}</option>
                  <option value="secret">{t('catalogue.mcp.form.aSecret')}</option>
                </Select>
              </Field>
              {row.mode === 'value' && (
                <Field className={styles.grow} label={t('catalogue.mcp.form.value')} hint={row.was ? t('catalogue.mcp.form.keepHint') : t('catalogue.mcp.form.valueHint')}>
                  <Input ref={(el: HTMLInputElement | null) => { values.current[row.id] = el; }} type="password" defaultValue="" autoComplete="new-password" spellCheck={false} disabled={disabled} />
                </Field>
              )}
              {row.mode === 'secret' && (
                <Field className={styles.grow} label={t('catalogue.mcp.form.secret')}>
                  <Select value={row.secret} disabled={disabled} onChange={(_, d) => set(row.id, { secret: d.value })}>
                    <option value="">{t('catalogue.mcp.form.chooseOne')}</option>
                    {secrets.map((s) => <option key={s} value={s}>{s}</option>)}
                  </Select>
                </Field>
              )}
              {!disabled && (
                <Tooltip content={t('catalogue.mcp.form.removeHeader', { name: row.header || t('catalogue.mcp.form.newHeader') })} relationship="label">
                  <Button appearance="subtle" icon={<DismissRegular />} onClick={() => { delete values.current[row.id]; onChange(rows.filter((r) => r.id !== row.id)); }} />
                </Tooltip>
              )}
            </div>
          </li>
        ))}
      </ul>
      {!disabled && <span><Button size="small" icon={<AddRegular />} onClick={() => onChange([...rows, { id: ++nextRow, header: '', mode: 'value', secret: '' }])}>{t('catalogue.mcp.form.addHeader')}</Button></span>}
    </fieldset>
  );
}

/** The fields a registration and a server's page share. */
function CommonFields({ form, change, problemOf, disabled }: {
  form: Registration; change: (next: Partial<Registration>) => void; problemOf: (field: string) => string | null; disabled: boolean;
}) {
  const { t } = useTranslation();
  return (
    <>
      <Field label={t('catalogue.mcp.form.name')} required validationMessage={problemOf('name')}>
        <Input value={form.name} disabled={disabled} onChange={(_, d) => change({ name: d.value })} />
      </Field>
      <Field label={t('catalogue.mcp.form.url')} hint={t('catalogue.mcp.form.urlHint')} required validationMessage={problemOf('url')}>
        <Input type="url" value={form.url} disabled={disabled} onChange={(_, d) => change({ url: d.value })} />
      </Field>
      <Field label={t('catalogue.mcp.form.defaultRisk')} hint={t('catalogue.mcp.form.defaultRiskHint')} validationMessage={problemOf('defaultRisk')}>
        <Select value={form.defaultRisk} disabled={disabled} onChange={(_, d) => change({ defaultRisk: d.value as Risk })}>
          {risks.map((r) => <option key={r} value={r}>{t(`catalogue.risk.${riskKey(r)}`)}</option>)}
        </Select>
      </Field>
    </>
  );
}

/** Checks a registration as the server does; the problems by field. */
function check(form: Registration, words: Words, withSlug: boolean): Record<string, string> {
  const problems: Record<string, string> = {};
  if (!form.name.trim()) problems.name = words.nameRequired;
  if (!isWebAddress(form.url.trim())) problems.url = words.urlRule;
  if (withSlug && form.slug.trim() !== '' && !isSlug(form.slug.trim())) problems.slug = words.slugRule;
  return problems;
}

/** The problems a refusal names, by the form's fields: a header's field error goes to its row. */
function serverProblems(error: unknown, rows: readonly HeaderRow[]): Record<string, string> {
  const placed: Record<string, string> = {};
  for (const p of fieldProblems(error)) {
    const header = /^header(?:s|Values)\.(.+)$/.exec(p.field)?.[1];
    const row = header === undefined ? undefined : rows.find((r) => r.header.trim() === header);
    placed[row ? `row${row.id}` : p.field.split('.')[0]!] = p.message;
  }
  return placed;
}

export function RegisterMcpServer({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const notify = useNotify();
  const navigate = useNavigate();
  const ws = useRequiredWorkspace().slug;
  const words = useWords();
  const secrets = useSecretNames(true);
  const [form, setForm] = useState<Registration>(blank);
  const [problems, setProblems] = useState<Record<string, string>>({});
  const values = useRef<Record<number, HTMLInputElement | null>>({});
  const change = (next: Partial<Registration>) => setForm((f) => ({ ...f, ...next }));
  const problemOf = (field: string) => problems[field] ?? null;
  return (
    <FormDialog open title={t('catalogue.mcp.register')} submitLabel={t('catalogue.mcp.form.registerIt')} onClose={onClose}
      onSubmit={async () => {
        const collected = collect(form, values.current, words);
        const found = { ...check(form, words, true), ...collected.problems };
        setProblems(found);
        if (Object.keys(found).length > 0) return false;
        try {
          const created = asMcpServer((await api.POST('/api/v1/workspaces/{workspace}/mcp-servers', {
            params: { path: { workspace: ws } }, body: { ...collected.body, ...(form.slug.trim() ? { slug: form.slug.trim() } : {}) },
          })).data!);
          void client.invalidateQueries({ queryKey: key(ws, 'mcp-servers') });
          void client.invalidateQueries({ queryKey: key(ws, 'secrets') });
          notify.success(t('catalogue.mcp.registered', { name: created.name }));
          void navigate(`/w/${ws}/catalogue/mcp/${created.slug}`);
        } catch (error) {
          setProblems(serverProblems(error, form.rows));
          throw error;
        } finally {
          for (const field of Object.values(values.current)) if (field) field.value = '';
        }
      }}>
      <CommonFields form={form} change={change} problemOf={problemOf} disabled={false} />
      <Field label={t('catalogue.mcp.form.slug')} hint={t('catalogue.mcp.form.slugHint')} validationMessage={problemOf('slug')}>
        <Input value={form.slug} onChange={(_, d) => change({ slug: d.value })} />
      </Field>
      <HeadersEditor rows={form.rows} onChange={(rows) => change({ rows })} values={values} problems={problems} secrets={secrets} disabled={false} />
      <Caption1>{t('catalogue.mcp.form.afterRegister')}</Caption1>
    </FormDialog>
  );
}

function RegistrationForm({ server }: { server: McpServer }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canChange = atLeast(workspace.role, 'admin');
  const words = useWords();
  const secrets = useSecretNames(canChange);
  const [draft, setDraft] = useState<Registration | null>(null);
  const [problems, setProblems] = useState<Record<string, string>>({});
  const values = useRef<Record<number, HTMLInputElement | null>>({});
  const [initial] = useState(() => registrationOf(server));
  const form = draft ?? initial;
  const change = (next: Partial<Registration>) => setDraft({ ...form, ...next });
  const save = useMutation({
    mutationFn: async (body: McpServerBody) =>
      asMcpServer((await api.PUT('/api/v1/workspaces/{workspace}/mcp-servers/{server}', { params: { path: { workspace: ws, server: server.slug } }, body })).data!),
    onSuccess: (saved) => {
      client.setQueryData(key(ws, 'mcp-servers', 'item', server.slug), saved);
      void client.invalidateQueries({ queryKey: key(ws, 'mcp-servers', 'list') });
      void client.invalidateQueries({ queryKey: key(ws, 'secrets') });
      notify.success(t('catalogue.mcp.saved', { name: saved.name }));
    },
    onError: (error) => setProblems(serverProblems(error, form.rows)),
  });
  const problemOf = (field: string) => problems[field] ?? null;
  const offered = (name: string) => form.allowedTools === null || form.allowedTools.includes(name);
  const setOffered = (name: string, on: boolean) => {
    const all = server.tools.map((x) => x.name);
    const next = (form.allowedTools ?? all).filter((x) => x !== name).concat(on ? [name] : []);
    change({ allowedTools: all.every((x) => next.includes(x)) && next.length === all.length ? null : next.sort() });
  };
  const discard = () => { setDraft(null); setProblems({}); save.reset(); for (const f of Object.values(values.current)) if (f) f.value = ''; };
  return (
    <form className={styles.card} aria-label={t('catalogue.mcp.registration')} noValidate
      onSubmit={(e) => {
        e.preventDefault();
        const collected = collect(form, values.current, words);
        const found = { ...check(form, words, false), ...collected.problems };
        setProblems(found);
        if (Object.keys(found).length > 0) return;
        for (const f of Object.values(values.current)) if (f) f.value = '';
        save.mutate(collected.body, { onSuccess: () => setDraft(null) });
      }}>
      <Subtitle2 as="h2">{t('catalogue.mcp.registration')}</Subtitle2>
      <CommonFields form={form} change={change} problemOf={problemOf} disabled={!canChange} />
      <HeadersEditor rows={form.rows} onChange={(rows) => change({ rows })} values={values} problems={problems} secrets={secrets} disabled={!canChange} />
      {server.tools.length > 0 && (
        <table className={styles.table} aria-label={t('catalogue.mcp.toolsOf', { name: server.name })}>
          <thead><tr><th>{t('catalogue.mcp.form.tool')}</th><th>{t('catalogue.mcp.form.riskOfTool')}</th><th>{t('catalogue.mcp.form.offered')}</th></tr></thead>
          <tbody>
            {server.tools.map((x) => (
              <tr key={x.name}>
                <td><Text>{x.name}</Text>{x.description && <Caption1 block className={styles.muted}>{x.description}</Caption1>}</td>
                <td>
                  <Select aria-label={t('catalogue.mcp.form.riskOf', { name: x.name })} value={form.toolRisks[x.name] ?? ''} disabled={!canChange}
                    onChange={(_, d) => {
                      const { [x.name]: _old, ...rest } = form.toolRisks;
                      change({ toolRisks: d.value ? { ...rest, [x.name]: d.value as Risk } : rest });
                    }}>
                    <option value="">{t('catalogue.mcp.form.serverDefault')}</option>
                    {risks.map((r) => <option key={r} value={r}>{t(`catalogue.risk.${riskKey(r)}`)}</option>)}
                  </Select>
                </td>
                <td><Checkbox aria-label={t('catalogue.mcp.form.offerTool', { name: x.name })} checked={offered(x.name)} disabled={!canChange} onChange={(_, d) => setOffered(x.name, d.checked === true)} /></td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {save.error !== null && <ErrorState error={save.error} compact />}
      {canChange && (
        <div className={styles.actions}>
          <Button disabled={!draft || save.isPending} onClick={discard}>{t('catalogue.mcp.form.discard')}</Button>
          <Button type="submit" appearance="primary" disabled={!draft || save.isPending}>{t('catalogue.mcp.form.save')}</Button>
        </div>
      )}
    </form>
  );
}

export function McpServerPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const navigate = useNavigate();
  const { server: slug = '' } = useParams();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canChange = atLeast(workspace.role, 'admin');
  const [deleting, setDeleting] = useState(false);
  const [inUse, setInUse] = useState<string | null>(null);
  const server = useQuery({
    queryKey: key(ws, 'mcp-servers', 'item', slug),
    queryFn: async ({ signal }) => asMcpServer((await api.GET('/api/v1/workspaces/{workspace}/mcp-servers/{server}', { signal, params: { path: { workspace: ws, server: slug } } })).data!),
  });
  const switchTo = useMutation({
    mutationFn: async (on: boolean) => {
      const path = { params: { path: { workspace: ws, server: slug } } };
      const answer = on ? await api.POST('/api/v1/workspaces/{workspace}/mcp-servers/{server}:enable', path) : await api.POST('/api/v1/workspaces/{workspace}/mcp-servers/{server}:disable', path);
      return asMcpServer(answer.data!);
    },
    onSuccess: (saved) => {
      client.setQueryData(key(ws, 'mcp-servers', 'item', slug), saved);
      void client.invalidateQueries({ queryKey: key(ws, 'mcp-servers', 'list') });
    },
    onError: (error) => notify.error(error),
  });
  const toggle = (on: boolean) => switchTo.mutate(on, {
    onSuccess: (saved) => notify.undoable(on ? t('catalogue.mcp.switchedOn', { name: saved.name }) : t('catalogue.mcp.switchedOff', { name: saved.name }), () => switchTo.mutate(!on)),
  });

  const back = <RouterLink className={styles.back} to={`/w/${ws}/catalogue/mcp`}><ArrowLeftRegular aria-hidden />{t('catalogue.mcp.back')}</RouterLink>;
  if (server.isPending) return <SkeletonBlock lines={6} label={t('app.loading')} />;
  if (server.error) return <div>{back}<ErrorState error={server.error} onRetry={() => void server.refetch()} /></div>;
  const it = server.data;
  return (
    <div>
      {back}
      <div className={styles.grid}>
        <Card className={styles.card} role="region" aria-label={it.name}>
          <div className={styles.head}>
            <span><Subtitle2 as="h2">{it.name}</Subtitle2><Caption1 block className={styles.muted}>{it.url}</Caption1></span>
            {!it.enabled && <Badge appearance="tint" color="subtle">{t('catalogue.tools.off')}</Badge>}
          </div>
          {!it.allowed && <MessageBar intent="warning"><MessageBarBody>{t('problem.outsidePolicy', { rule: it.policyRules.join('; ') })}</MessageBarBody></MessageBar>}
          {it.refreshError && <MessageBar intent="error"><MessageBarBody>{t('catalogue.mcp.refreshFailed', { reason: it.refreshError })}</MessageBarBody></MessageBar>}
          <Caption1>{t('catalogue.mcp.agentName', { slug: it.slug })}</Caption1>
          <Caption1>{it.refreshedAt ? t('catalogue.mcp.readWhen', { when: formatRelative(it.refreshedAt) }) : t('catalogue.mcp.neverRead')}</Caption1>
          <Caption1>{it.acceptedAt ? t('catalogue.mcp.acceptedWhen', { when: formatRelative(it.acceptedAt), who: it.acceptedBy ?? '' }) : t('catalogue.mcp.neverAccepted')}</Caption1>
          {canChange && (
            <div className={styles.head}>
              <Switch checked={it.enabled} disabled={switchTo.isPending} onChange={(_, d) => toggle(d.checked)} label={it.enabled ? t('catalogue.mcp.on') : t('catalogue.mcp.offHint')} />
              <Button appearance="subtle" icon={<DeleteRegular />} onClick={() => { setInUse(null); setDeleting(true); }}>{t('catalogue.mcp.delete')}</Button>
            </div>
          )}
        </Card>
        <Card className={styles.card}><RegistrationForm key={`${it.slug}:${JSON.stringify([it.headers, it.toolRisks, it.allowedTools, it.name, it.url, it.defaultRisk])}`} server={it} /></Card>
      </div>
      <ConfirmDialog open={deleting} title={t('catalogue.mcp.deleteTitle', { name: it.name })} confirmLabel={t('catalogue.mcp.delete')} danger onClose={() => setDeleting(false)}
        onConfirm={async () => {
          try {
            await api.DELETE('/api/v1/workspaces/{workspace}/mcp-servers/{server}', { params: { path: { workspace: ws, server: slug } } });
          } catch (error) {
            if (isApiError(error, 'studio.catalogue.in_use')) setInUse(error.problem.details?.versions?.split(',').join(', ') ?? error.problem.detail ?? '');
            throw error;
          }
          client.removeQueries({ queryKey: key(ws, 'mcp-servers', 'item', slug) });
          void client.invalidateQueries({ queryKey: key(ws, 'mcp-servers') });
          void client.invalidateQueries({ queryKey: key(ws, 'secrets') });
          notify.success(t('catalogue.mcp.deleted', { name: it.name }));
          void navigate(`/w/${ws}/catalogue/mcp`);
        }}>
        <Text>{t('catalogue.mcp.deleteBody')}</Text>
        {inUse && <MessageBar intent="warning"><MessageBarBody>{t('catalogue.mcp.inUse', { versions: inUse })}</MessageBarBody></MessageBar>}
      </ConfirmDialog>
    </div>
  );
}
