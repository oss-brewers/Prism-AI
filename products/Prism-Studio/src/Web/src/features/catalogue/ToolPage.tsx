// A tool's page (design 12, section 6.9; STU-CAT-3): its descriptor, source settings, credential and Test. An administrator changes its
// registration (sent back whole: a PUT replaces it, and a version published before keeps the one it pinned), switches it on or off (undone from
// the toast, so not confirmed), and deletes it after a confirmation that says what stops working; a live version that pins it keeps it. A
// built-in tool is only switched on or off. A builder reads it and tries it, with its own credential or another. An imported tool shows the
// server it was registered with, and its registration sends that server back, or the address an administrator gives in its place: the page
// has no route that reads a kept description's servers, so the server is typed, not picked.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowLeftRegular, DeleteRegular, PlayRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, useNavigate, useParams } from 'react-router';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { isApiError } from '@/api/problems';
import {
  asToolCredential, asToolDetail, asToolTest, parsePlacement, toolBody, type CredentialPlacement, type ToolChange, type ToolDetail,
} from '@/api/tools';
import { formatDuration, formatRelative } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { fieldProblems } from '@/forms/serverErrors';
import { SchemaFields } from '@/forms/SchemaFields';
import { CodeBlock } from '@/ui/CodeBlock';
import { ConfirmDialog } from '@/ui/Dialogs';
import {
  Badge, Button, Caption1, Card, Field, Input, makeStyles, MessageBar, MessageBarBody, Select, Subtitle2, Switch, Text, Textarea, tokens,
} from '@/ui/primitives';
import { ErrorState, SkeletonBlock } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { RiskBadge } from './Tools';

const useStyles = makeStyles({
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(340px, 1fr))', alignItems: 'start' },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  head: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
  back: { display: 'inline-flex', gap: tokens.spacingHorizontalXS, alignItems: 'center', marginBlockEnd: tokens.spacingVerticalM },
  actions: { display: 'flex', gap: tokens.spacingHorizontalS, justifyContent: 'end' },
  mono: { fontFamily: tokens.fontFamilyMonospace },
});

const risks = ['ReadOnly', 'StateChanging', 'Destructive'] as const;
const riskKey = (r: string) => (r === 'Destructive' ? 'destructive' : r === 'StateChanging' ? 'stateChanging' : 'readOnly');
const methods = ['GET', 'POST', 'PUT', 'PATCH', 'DELETE'] as const;
const placements = ['bearer', 'basic', 'header', 'query'] as const;

/** The page's form: the change, with the inputs' schema and the time limit as typed. */
interface Draft extends Omit<ToolChange, 'inputSchema' | 'timeoutSeconds'> { schema: string; timeout: string }

function draftOf(tool: ToolDetail): Draft {
  return {
    name: tool.name, description: tool.description ?? '', risk: tool.risk, credential: tool.credential ?? '', placement: parsePlacement(tool.settings.credentialPlacement),
    timeout: String(tool.timeoutSeconds), schema: JSON.stringify(tool.inputSchema ?? { type: 'object', properties: {} }, null, 2), sharing: tool.sharing,
    ...(tool.source === 'http' && !tool.origin && tool.request ? { request: { method: tool.request.method, url: tool.request.url } } : {}),
    ...(tool.origin?.kind === 'openapi' ? { server: tool.origin.server ?? '' } : {}),
  };
}

function parseSchema(text: string): Record<string, unknown> | null {
  try {
    const value: unknown = JSON.parse(text);
    return typeof value === 'object' && value !== null && !Array.isArray(value) && (value as { type?: unknown }).type === 'object' ? value as Record<string, unknown> : null;
  } catch {
    return null;
  }
}

function SourceLine({ tool }: { tool: ToolDetail }) {
  const { t } = useTranslation();
  if (tool.builtin) return <Caption1>{t('catalogue.toolPage.sourceBuiltin')}</Caption1>;
  if (tool.origin?.kind === 'openapi') {
    return (
      <Caption1>
        {tool.origin.server
          ? t('catalogue.toolPage.sourceOpenApiAt', { operation: tool.origin.operation, server: tool.origin.server })
          : t('catalogue.toolPage.sourceOpenApi', { operation: tool.origin.operation })}
      </Caption1>
    );
  }
  if (tool.source === 'http') return <Caption1>{t('catalogue.toolPage.sourceRequest')}</Caption1>;
  return <Caption1>{t('catalogue.toolPage.sourceOther', { kind: tool.source })}</Caption1>;
}

function Settings({ tool, credentials }: { tool: ToolDetail; credentials: readonly string[] }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const ws = useRequiredWorkspace().slug;
  const [draft, setDraft] = useState<Draft | null>(null);
  const [tried, setTried] = useState(false);
  const current = draft ?? draftOf(tool);
  const change = (next: Partial<Draft>) => setDraft({ ...current, ...next });
  const schema = parseSchema(current.schema);
  const timeout = Number(current.timeout);
  const timeoutOk = Number.isInteger(timeout) && timeout >= 1 && timeout <= 600;
  const placementOk = !current.credential || (current.placement.kind !== 'header' && current.placement.kind !== 'query') || current.placement.name.trim() !== '';
  const nameOk = current.name.trim() !== '';
  const urlOk = !current.request || /^https?:\/\//.test(current.request.url);
  // An imported tool's server: an absolute http or https address. A tool registered before the server was recorded may leave it empty, and
  // keeps the one it has.
  const server = current.server?.trim() ?? '';
  const serverOk = current.server === undefined || (server === '' ? !tool.origin?.server : /^https?:\/\/[^\s/]+/.test(server));
  const save = useMutation({
    mutationFn: async () => {
      const body = toolBody(tool, {
        name: current.name, description: current.description, risk: current.risk, credential: current.credential, placement: current.placement,
        timeoutSeconds: timeout, inputSchema: schema!, sharing: current.sharing, ...(current.request ? { request: current.request } : {}),
        ...(server ? { server } : {}),
      });
      return asToolDetail((await api.PUT('/api/v1/workspaces/{workspace}/tools/{slug}', { params: { path: { workspace: ws, slug: tool.slug } }, body })).data!);
    },
    onSuccess: (saved) => {
      client.setQueryData(key(ws, 'tools', 'item', tool.slug), saved);
      void client.invalidateQueries({ queryKey: key(ws, 'tools'), predicate: (q) => q.queryKey[2] !== 'item' });
      setDraft(null);
      setTried(false);
      notify.success(t('catalogue.toolPage.saved', { name: saved.name }));
    },
  });
  const problems = fieldProblems(save.error);
  const problemOf = (...fields: string[]) => problems.find((p) => fields.some((f) => p.field === f || p.field.startsWith(`${f}.`)))?.message ?? null;
  const http = tool.source === 'http';
  const placementName = current.placement.kind === 'header' || current.placement.kind === 'query' ? current.placement.name : '';
  const options = current.credential && !credentials.includes(current.credential) ? [current.credential, ...credentials] : credentials;
  return (
    <form className={styles.card} aria-label={t('catalogue.toolPage.settings')} noValidate
      onSubmit={(e) => { e.preventDefault(); setTried(true); if (nameOk && urlOk && serverOk && schema && timeoutOk && placementOk) save.mutate(); }}>
      <Subtitle2 as="h2">{t('catalogue.toolPage.settings')}</Subtitle2>
      <Field label={t('catalogue.toolPage.name')} validationMessage={(tried && !nameOk ? t('catalogue.toolPage.nameRequired') : null) ?? problemOf('name')}>
        <Input value={current.name} onChange={(_, d) => change({ name: d.value })} />
      </Field>
      <Field label={t('catalogue.toolPage.description')} hint={t('catalogue.toolPage.descriptionHint')} validationMessage={problemOf('description')}>
        <Textarea value={current.description} rows={3} onChange={(_, d) => change({ description: d.value })} />
      </Field>
      <Field label={t('catalogue.toolPage.risk')} validationMessage={problemOf('risk')}>
        <Select value={current.risk} onChange={(_, d) => change({ risk: d.value })}>
          {risks.map((r) => <option key={r} value={r}>{t(`catalogue.risk.${riskKey(r)}`)}</option>)}
        </Select>
      </Field>
      {current.request && (
        <>
          <Field label={t('catalogue.tools.request.method')}>
            <Select value={current.request.method} onChange={(_, d) => change({ request: { ...current.request!, method: d.value } })}>{methods.map((m) => <option key={m}>{m}</option>)}</Select>
          </Field>
          <Field label={t('catalogue.tools.request.url')} hint={t('catalogue.tools.request.urlHint')}
            validationMessage={(tried && !urlOk ? t('catalogue.toolPage.urlRule') : null) ?? problemOf('settings', 'source')}>
            <Input value={current.request.url} onChange={(_, d) => change({ request: { ...current.request!, url: d.value } })} />
          </Field>
        </>
      )}
      {current.server !== undefined && (
        <Field label={t('catalogue.toolPage.server')} hint={t('catalogue.toolPage.serverHint')}
          validationMessage={(tried && !serverOk ? t('catalogue.toolPage.serverRule') : null) ?? problemOf('server')}>
          <Input type="url" value={current.server} spellCheck={false} onChange={(_, d) => change({ server: d.value })} />
        </Field>
      )}
      <Field label={t('catalogue.toolPage.credential')} hint={t('catalogue.toolPage.credentialHint')} validationMessage={problemOf('credential')}>
        <Select value={current.credential} onChange={(_, d) => change({ credential: d.value })}>
          <option value="">{t('catalogue.toolPage.noCredential')}</option>
          {options.map((c) => <option key={c} value={c}>{c}</option>)}
        </Select>
      </Field>
      {http && current.credential !== '' && (
        <div className={styles.row}>
          <Field label={t('catalogue.toolPage.placement')}>
            <Select value={current.placement.kind} onChange={(_, d) => {
              const kind = d.value as CredentialPlacement['kind'];
              change({ placement: kind === 'header' || kind === 'query' ? { kind, name: placementName } : { kind } });
            }}>
              {placements.map((p) => <option key={p} value={p}>{t(`catalogue.toolPage.placements.${p}`)}</option>)}
            </Select>
          </Field>
          {(current.placement.kind === 'header' || current.placement.kind === 'query') && (
            <Field label={current.placement.kind === 'header' ? t('catalogue.toolPage.headerName') : t('catalogue.toolPage.parameterName')}
              validationMessage={tried && !placementOk ? t('catalogue.toolPage.placementName') : null}>
              <Input value={placementName} onChange={(_, d) => change({ placement: { kind: current.placement.kind as 'header' | 'query', name: d.value } })} />
            </Field>
          )}
        </div>
      )}
      <Field label={t('catalogue.toolPage.timeout')} validationMessage={(tried && !timeoutOk ? t('catalogue.toolPage.timeoutRule') : null) ?? problemOf('timeoutSeconds')}>
        <Input type="number" min={1} max={600} value={current.timeout} onChange={(_, d) => change({ timeout: d.value })} />
      </Field>
      <Field label={t('catalogue.toolPage.sharing')}>
        <Select value={current.sharing} onChange={(_, d) => change({ sharing: d.value })}>
          <option value="workspace">{t('catalogue.toolPage.sharedWorkspace')}</option>
          <option value="private">{t('catalogue.toolPage.sharedPrivate')}</option>
        </Select>
      </Field>
      <Field label={t('catalogue.toolPage.inputs')} hint={t('catalogue.toolPage.inputsHint')}
        validationMessage={(tried && !schema ? t('catalogue.toolPage.inputsRule') : null) ?? problemOf('inputSchema')}>
        <Textarea className={styles.mono} value={current.schema} rows={8} onChange={(_, d) => change({ schema: d.value })} />
      </Field>
      {save.error !== null && <ErrorState error={save.error} compact />}
      <div className={styles.actions}>
        <Button disabled={!draft || save.isPending} onClick={() => { setDraft(null); setTried(false); save.reset(); }}>{t('catalogue.toolPage.discard')}</Button>
        <Button type="submit" appearance="primary" disabled={!draft || save.isPending}>{t('catalogue.toolPage.save')}</Button>
      </div>
    </form>
  );
}

function TestPane({ tool, credentials }: { tool: ToolDetail; credentials: readonly string[] }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const ws = useRequiredWorkspace().slug;
  const [args, setArgs] = useState<Record<string, unknown>>({});
  const [credential, setCredential] = useState('');
  const test = useMutation({
    mutationFn: async () => asToolTest((await api.POST('/api/v1/workspaces/{workspace}/tools/{slug}:test', {
      params: { path: { workspace: ws, slug: tool.slug } }, body: { arguments: args, ...(credential ? { credential } : {}) },
    })).data!),
  });
  return (
    <Card className={styles.card} role="region" aria-label={t('catalogue.tools.test')}>
      <Subtitle2 as="h2">{t('catalogue.tools.test')}</Subtitle2>
      <SchemaFields schema={tool.inputSchema} value={args} onChange={setArgs} />
      {credentials.length > 0 && (
        <Field label={t('catalogue.toolPage.testCredential')}>
          <Select value={credential} onChange={(_, d) => setCredential(d.value)}>
            <option value="">{tool.credential ? t('catalogue.toolPage.itsOwn', { name: tool.credential }) : t('catalogue.toolPage.noCredential')}</option>
            {credentials.filter((c) => c !== tool.credential).map((c) => <option key={c} value={c}>{c}</option>)}
          </Select>
        </Field>
      )}
      <span><Button icon={<PlayRegular />} disabled={test.isPending} onClick={() => test.mutate()}>{t('catalogue.tools.runTest')}</Button></span>
      {test.data && <><Caption1 role="status">{t('catalogue.tools.result', { status: test.data.succeeded ? 'ok' : `failed${test.data.status ? ` (${test.data.status})` : ''}`, time: formatDuration(test.data.durationMs) })}</Caption1><CodeBlock code={test.data.result} language="json" /></>}
      {test.error && <ErrorState error={test.error} compact />}
    </Card>
  );
}

export function ToolPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const navigate = useNavigate();
  const { tool: slug = '' } = useParams();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canChange = atLeast(workspace.role, 'admin');
  const canTest = atLeast(workspace.role, 'builder');
  const [deleting, setDeleting] = useState(false);
  const [inUse, setInUse] = useState<string | null>(null);
  const tool = useQuery({
    queryKey: key(ws, 'tools', 'item', slug),
    queryFn: async ({ signal }) => asToolDetail((await api.GET('/api/v1/workspaces/{workspace}/tools/{slug}', { signal, params: { path: { workspace: ws, slug } } })).data!),
  });
  const credentials = useQuery({
    queryKey: key(ws, 'tools', 'credentials'),
    enabled: canTest,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/tool-credentials', { signal, params: { path: { workspace: ws } } })).data!.items.map(asToolCredential),
  });
  const switchTo = useMutation({
    mutationFn: async (on: boolean) => {
      const path = { params: { path: { workspace: ws, slug } } };
      const answer = on ? await api.POST('/api/v1/workspaces/{workspace}/tools/{slug}:enable', path) : await api.POST('/api/v1/workspaces/{workspace}/tools/{slug}:disable', path);
      return asToolDetail(answer.data!);
    },
    onSuccess: (saved) => {
      client.setQueryData(key(ws, 'tools', 'item', slug), saved);
      void client.invalidateQueries({ queryKey: key(ws, 'tools', 'list') });
    },
    onError: (error) => notify.error(error),
  });
  const toggle = (on: boolean) => {
    switchTo.mutate(on, {
      onSuccess: (saved) => notify.undoable(on ? t('catalogue.toolPage.switchedOn', { name: saved.name }) : t('catalogue.toolPage.switchedOff', { name: saved.name }), () => switchTo.mutate(!on)),
    });
  };

  const back = <RouterLink className={styles.back} to={`/w/${ws}/catalogue/tools`}><ArrowLeftRegular aria-hidden />{t('catalogue.toolPage.back')}</RouterLink>;
  if (tool.isPending) return <SkeletonBlock lines={6} label={t('app.loading')} />;
  if (tool.error) return <div>{back}<ErrorState error={tool.error} onRetry={() => void tool.refetch()} /></div>;
  const it = tool.data;
  const names = (credentials.data ?? []).map((c) => c.name);
  return (
    <div>
      {back}
      <div className={styles.grid}>
        <Card className={styles.card} role="region" aria-label={it.name}>
          <div className={styles.head}>
            <Subtitle2 as="h2">{it.name}</Subtitle2>
            <span className={styles.row}>
              {!it.enabled && <Badge appearance="tint" color="subtle">{t('catalogue.tools.off')}</Badge>}
              {it.builtin && <Badge appearance="tint" color="brand">{t('catalogue.toolPage.builtin')}</Badge>}
              <RiskBadge risk={it.risk} />
            </span>
          </div>
          {it.description && <Text>{it.description}</Text>}
          {!it.allowed && <MessageBar intent="warning"><MessageBarBody>{t('problem.outsidePolicy', { rule: it.policyRules.join('; ') })}</MessageBarBody></MessageBar>}
          <Caption1>{it.waitsForApproval ? t('catalogue.tools.waitsBecause', { rule: it.approvalRule ?? '' }) : t('catalogue.tools.runsAtOnce')}</Caption1>
          <SourceLine tool={it} />
          {it.request && <CodeBlock code={`${it.request.method} ${it.request.url}`} language="http" />}
          <Caption1>{it.credential ? t('catalogue.toolPage.readsCredential', { name: it.credential }) : t('catalogue.toolPage.readsNoCredential')}</Caption1>
          <Caption1 className={styles.muted}>{t('catalogue.toolPage.modelName', { name: it.modelName })}{it.updatedAt ? ` · ${t('catalogue.toolPage.changed', { when: formatRelative(it.updatedAt) })}` : ''}</Caption1>
          {it.inputSchema && <><Caption1>{t('catalogue.tools.descriptor')}</Caption1><CodeBlock code={JSON.stringify(it.inputSchema, null, 2)} language="json" /></>}
          {canChange && (
            <div className={styles.head}>
              <Switch checked={it.enabled} disabled={switchTo.isPending} onChange={(_, d) => toggle(d.checked)}
                label={it.enabled ? t('catalogue.toolPage.on') : t('catalogue.toolPage.offHint')} />
              {!it.builtin && <Button appearance="subtle" icon={<DeleteRegular />} onClick={() => { setInUse(null); setDeleting(true); }}>{t('catalogue.toolPage.delete')}</Button>}
            </div>
          )}
        </Card>
        {canChange && !it.builtin && <Card className={styles.card}><Settings key={it.registrationHash} tool={it} credentials={names} /></Card>}
        {canTest && <TestPane tool={it} credentials={names} />}
      </div>
      <ConfirmDialog open={deleting} title={t('catalogue.toolPage.deleteTitle', { name: it.name })} confirmLabel={t('catalogue.toolPage.delete')} danger onClose={() => setDeleting(false)}
        onConfirm={async () => {
          try {
            await api.DELETE('/api/v1/workspaces/{workspace}/tools/{slug}', { params: { path: { workspace: ws, slug } } });
          } catch (error) {
            if (isApiError(error, 'studio.catalogue.in_use')) setInUse(error.problem.details?.versions?.split(',').join(', ') ?? error.problem.detail ?? '');
            throw error;
          }
          client.removeQueries({ queryKey: key(ws, 'tools', 'item', slug) });
          void client.invalidateQueries({ queryKey: key(ws, 'tools') });
          notify.success(t('catalogue.toolPage.deleted', { name: it.name }));
          void navigate(`/w/${ws}/catalogue/tools`);
        }}>
        <Text>{t('catalogue.toolPage.deleteBody')}</Text>
        {inUse && <MessageBar intent="warning"><MessageBarBody>{t('catalogue.toolPage.inUse', { versions: inUse })}</MessageBarBody></MessageBar>}
      </ConfirmDialog>
    </div>
  );
}
