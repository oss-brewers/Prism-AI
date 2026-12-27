// Tools and MCP servers (design 12, section 6.9; STU-CAT-4 to STU-CAT-6): the tools with their risk and whether a call waits for approval
// under the policy; a tool's page with its descriptor and Test; Import from OpenAPI by dropping or choosing a description, or by its address,
// with the operations to pick; a tool made from one HTTP request with placeholders. An MCP server's tools with their risks; Refresh; a
// changed list shown as a difference to Accept.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowSyncRegular, CheckmarkRegular, PlayRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, useParams } from 'react-router';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { asMcpServer, type McpServer } from '@/api/mcp';
import { asTool, asToolTest, type Risk, type ToolEntry } from '@/api/tools';
import { formatDuration } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { SchemaFields } from '@/forms/SchemaFields';
import { CodeBlock } from '@/ui/CodeBlock';
import { FormDialog } from '@/ui/Dialogs';
import { DropZone } from '@/ui/DropZone';
import { Badge, Button, Caption1, Card, Checkbox, Field, Input, makeStyles, Select, Subtitle2, Text, tokens } from '@/ui/primitives';
import { EmptyState, ErrorState, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  item: { display: 'flex', gap: tokens.spacingHorizontalM, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(340px, 1fr))', alignItems: 'start' },
  muted: { color: tokens.colorNeutralForeground3 },
  toolbar: { display: 'flex', gap: tokens.spacingHorizontalS, marginBlockEnd: tokens.spacingVerticalM, flexWrap: 'wrap' },
});

const riskColour: Record<string, 'informative' | 'warning' | 'danger'> = { ReadOnly: 'informative', StateChanging: 'warning', Destructive: 'danger' };
const riskKey = (r: string) => (r === 'Destructive' ? 'destructive' : r === 'StateChanging' ? 'stateChanging' : 'readOnly');

export function RiskBadge({ risk }: { risk: Risk | string }) {
  const { t } = useTranslation();
  return <Badge appearance="tint" color={riskColour[risk] ?? 'informative'}>{t(`catalogue.risk.${riskKey(risk)}`)}</Badge>;
}

/** The placeholders of a request's address and headers: `{name}`. */
export function placeholdersOf(text: string): string[] {
  return [...new Set([...text.matchAll(/\{([A-Za-z_][A-Za-z0-9_]*)\}/g)].map((m) => m[1]!))];
}

function ImportDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const ws = useRequiredWorkspace().slug;
  const [address, setAddress] = useState('');
  const [operations, setOperations] = useState<{ id: string; method: string; path: string; summary?: string | null; risk: Risk | string }[] | null>(null);
  const [description, setDescription] = useState('');
  const [picked, setPicked] = useState<Set<string>>(new Set());
  const read = async (body: { url?: string; document?: string }) => {
    const found = (await api.POST('/api/v1/workspaces/{workspace}/tools:from-openapi', { params: { path: { workspace: ws } }, body })).data!;
    setDescription(found.document);
    setOperations(found.items);
    setPicked(new Set(found.items.filter((o) => o.risk === 'ReadOnly').map((o) => o.id)));
  };
  return (
    <FormDialog open={open} title={t('catalogue.tools.import.title')} submitLabel={operations ? t('catalogue.tools.import.add', { count: picked.size }) : t('catalogue.tools.import.read')}
      submitDisabled={operations ? picked.size === 0 : address.trim() === ''} onClose={onClose}
      onSubmit={async () => {
        if (!operations) { await read({ url: address.trim() }); return false; }
        for (const o of operations.filter((x) => picked.has(x.id))) {
          await api.POST('/api/v1/workspaces/{workspace}/tools', { params: { path: { workspace: ws } }, body: { name: o.summary ?? o.id, document: description, operation: o.id, source: 'openapi', risk: o.risk } });
        }
        void client.invalidateQueries({ queryKey: key(ws, 'tools') });
        return true;
      }}>
      {!operations ? (
        <>
          <DropZone accept={['.json', '.yaml', '.yml', 'application/json']} describe={(n) => t('catalogue.tools.import.drop', { count: n })} browseLabel={t('catalogue.tools.import.choose')}
            onFiles={(files) => { void files[0]?.text().then((document) => read({ document })); }} />
          <Field label={t('catalogue.tools.import.address')}><Input value={address} onChange={(_, d) => setAddress(d.value)} /></Field>
        </>
      ) : (
        <fieldset style={{ border: 0, padding: 0, margin: 0, display: 'grid', gap: 4 }}>
          <legend><Text weight="semibold">{t('catalogue.tools.import.pick')}</Text></legend>
          {operations.map((o) => (
            <Checkbox key={o.id} checked={picked.has(o.id)} label={<>{o.method} {o.path} — {o.summary ?? o.id} <RiskBadge risk={o.risk} /></>}
              onChange={(_, d) => setPicked((s) => { const n = new Set(s); if (d.checked === true) n.add(o.id); else n.delete(o.id); return n; })} />
          ))}
        </fieldset>
      )}
    </FormDialog>
  );
}

function RequestDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const ws = useRequiredWorkspace().slug;
  const [name, setName] = useState('');
  const [method, setMethod] = useState('GET');
  const [url, setUrl] = useState('');
  const placeholders = placeholdersOf(url);
  return (
    <FormDialog open={open} title={t('catalogue.tools.request.title')} submitLabel={t('catalogue.tools.request.make')} submitDisabled={!name.trim() || !/^https?:\/\//.test(url)} onClose={onClose}
      onSubmit={async () => {
        await api.POST('/api/v1/workspaces/{workspace}/tools', { params: { path: { workspace: ws } }, body: {
          name: name.trim(), request: { method, url }, risk: method === 'GET' ? 'ReadOnly' : method === 'DELETE' ? 'Destructive' : 'StateChanging',
          inputSchema: { type: 'object', properties: Object.fromEntries(placeholders.map((p) => [p, { type: 'string', title: p }])), required: placeholders },
        } });
        void client.invalidateQueries({ queryKey: key(ws, 'tools') });
      }}>
      <Field label={t('catalogue.tools.request.name')} required><Input value={name} onChange={(_, d) => setName(d.value)} /></Field>
      <Field label={t('catalogue.tools.request.method')}>
        <Select value={method} onChange={(_, d) => setMethod(d.value)}>{['GET', 'POST', 'PUT', 'PATCH', 'DELETE'].map((m) => <option key={m}>{m}</option>)}</Select>
      </Field>
      <Field label={t('catalogue.tools.request.url')} hint={t('catalogue.tools.request.urlHint')}><Input value={url} onChange={(_, d) => setUrl(d.value)} /></Field>
      {placeholders.length > 0 && <Caption1>{t('catalogue.tools.request.placeholders', { names: placeholders.join(', ') })}</Caption1>}
    </FormDialog>
  );
}

export function ToolsList() {
  const { t } = useTranslation();
  const styles = useStyles();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canChange = atLeast(workspace.role, 'admin');
  const [dialog, setDialog] = useState<'import' | 'request' | null>(null);
  const tools = useQuery({
    queryKey: key(ws, 'tools', 'list'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/tools', { signal, params: { path: { workspace: ws } } })).data!.items.map(asTool),
  });
  return (
    <div>
      {canChange && (
        <div className={styles.toolbar}>
          <Button onClick={() => setDialog('import')}>{t('catalogue.tools.import.title')}</Button>
          <Button onClick={() => setDialog('request')}>{t('catalogue.tools.request.title')}</Button>
        </div>
      )}
      {tools.isPending ? <SkeletonRows rows={3} label={t('app.loading')} /> : tools.error ? <ErrorState error={tools.error} onRetry={() => void tools.refetch()} /> : (tools.data ?? []).length === 0 ? (
        <EmptyState title={t('catalogue.tools.none')} compact />
      ) : (
        <ul className={styles.list} aria-label={t('catalogue.tab.tools')}>
          {tools.data!.map((tool) => (
            <li key={tool.id} className={styles.item}>
              <span>
                <RouterLink to={`/w/${ws}/catalogue/tools/${tool.slug}`}><Text weight="semibold">{tool.name}</Text></RouterLink>
                {tool.description && <Caption1 block className={styles.muted}>{tool.description}</Caption1>}
              </span>
              <span className={styles.row}>
                <RiskBadge risk={tool.risk} />
                <Caption1>{tool.waitsForApproval ? t('catalogue.tools.waits') : t('catalogue.tools.runsAtOnce')}</Caption1>
              </span>
            </li>
          ))}
        </ul>
      )}
      {dialog === 'import' && <ImportDialog open onClose={() => setDialog(null)} />}
      {dialog === 'request' && <RequestDialog open onClose={() => setDialog(null)} />}
    </div>
  );
}

export function ToolPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const { tool: slug = '' } = useParams();
  const ws = useRequiredWorkspace().slug;
  const tools = useQuery({
    queryKey: key(ws, 'tools', 'list'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/tools', { signal, params: { path: { workspace: ws } } })).data!.items.map(asTool),
  });
  const [args, setArgs] = useState<Record<string, unknown>>({});
  const test = useMutation({
    mutationFn: async () => asToolTest((await api.POST('/api/v1/workspaces/{workspace}/tools/{slug}:test', { params: { path: { workspace: ws, slug } }, body: { arguments: args } })).data!),
  });
  if (tools.isPending) return <SkeletonRows rows={3} label={t('app.loading')} />;
  const tool: ToolEntry | undefined = tools.data?.find((x) => x.slug === slug);
  if (!tool) return <ErrorState error={tools.error ?? new Error('not found')} />;
  return (
    <div className={styles.grid}>
      <Card className={styles.card}>
        <Subtitle2 as="h2">{tool.name}</Subtitle2>
        {tool.description && <Text>{tool.description}</Text>}
        <div className={styles.row}><RiskBadge risk={tool.risk} /><Caption1>{tool.waitsForApproval ? t('catalogue.tools.waitsBecause', { rule: tool.approvalRule ?? '' }) : t('catalogue.tools.runsAtOnce')}</Caption1></div>
        {tool.request && <CodeBlock code={`${tool.request.method} ${tool.request.url}`} language="http" />}
        {tool.inputSchema && <><Caption1>{t('catalogue.tools.descriptor')}</Caption1><CodeBlock code={JSON.stringify(tool.inputSchema, null, 2)} language="json" /></>}
      </Card>
      <Card className={styles.card} role="region" aria-label={t('catalogue.tools.test')}>
        <Subtitle2 as="h2">{t('catalogue.tools.test')}</Subtitle2>
        <SchemaFields schema={tool.inputSchema} value={args} onChange={setArgs} />
        <span><Button icon={<PlayRegular />} disabled={test.isPending} onClick={() => test.mutate()}>{t('catalogue.tools.runTest')}</Button></span>
        {test.data && <><Caption1>{t('catalogue.tools.result', { status: test.data.succeeded ? 'ok' : `failed${test.data.status ? ` (${test.data.status})` : ''}`, time: formatDuration(test.data.durationMs) })}</Caption1><CodeBlock code={test.data.result} language="json" /></>}
        {test.error && <ErrorState error={test.error} compact />}
      </Card>
    </div>
  );
}

export function McpServers() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canChange = atLeast(workspace.role, 'admin');
  const servers = useQuery({
    queryKey: key(ws, 'mcp-servers', 'list'),
    queryFn: async ({ signal }) => ({ items: (await api.GET('/api/v1/workspaces/{workspace}/mcp-servers', { signal, params: { path: { workspace: ws } } })).data!.items.map(asMcpServer) }),
  });
  const replace = (server: McpServer) => client.setQueryData<{ items: McpServer[] }>(key(ws, 'mcp-servers', 'list'), (page) => page && { ...page, items: page.items.map((s) => (s.id === server.id ? server : s)) });
  const refresh = useMutation({
    mutationFn: async (slug: string) => asMcpServer((await api.POST('/api/v1/workspaces/{workspace}/mcp-servers/{server}:refresh', { params: { path: { workspace: ws, server: slug } } })).data!),
    onSuccess: replace,
  });
  const accept = useMutation({
    mutationFn: async (server: McpServer) => {
      const names = [...(server.pending?.added ?? []).map((a) => a.name), ...(server.pending?.changed ?? []).map((c) => c.name), ...server.tools.map((x) => x.name)];
      const body = { tools: names, ...(server.toolsHash ? { toolsHash: server.toolsHash } : {}) };
      return asMcpServer((await api.POST('/api/v1/workspaces/{workspace}/mcp-servers/{server}:accept-tools', { params: { path: { workspace: ws, server: server.slug } }, body })).data!);
    },
    onSuccess: (server) => { replace(server); notify.success(t('catalogue.mcp.accepted', { name: server.name })); },
  });
  if (servers.isPending) return <SkeletonRows rows={3} label={t('app.loading')} />;
  if (servers.error) return <ErrorState error={servers.error} onRetry={() => void servers.refetch()} />;
  const items = servers.data?.items ?? [];
  if (items.length === 0) return <EmptyState title={t('catalogue.mcp.none')} compact />;
  return (
    <div className={styles.grid}>
      {items.map((server) => (
        <Card key={server.id} className={styles.card} role="region" aria-label={server.name}>
          <div className={styles.item}>
            <span><Subtitle2 as="h2">{server.name}</Subtitle2><Caption1 block className={styles.muted}>{server.url}</Caption1></span>
            {canChange && <Button icon={<ArrowSyncRegular />} disabled={refresh.isPending} onClick={() => refresh.mutate(server.slug)}>{t('catalogue.mcp.refresh')}</Button>}
          </div>
          <ul className={styles.list} aria-label={t('catalogue.mcp.toolsOf', { name: server.name })}>
            {server.tools.map((x) => <li key={x.name} className={styles.item}><Text>{x.name}</Text><RiskBadge risk={x.risk} /></li>)}
          </ul>
          {server.pending && (
            <section aria-label={t('catalogue.mcp.difference')} className={styles.card}>
              <Text weight="semibold">{t('catalogue.mcp.difference')}</Text>
              <ul className={styles.list}>
                {server.pending.added.map((x) => <li key={`a${x.name}`} className={styles.item}><Text>{t('catalogue.mcp.added', { name: x.name })}</Text><RiskBadge risk={x.risk} /></li>)}
                {server.pending.changed.map((x) => <li key={`c${x.name}`} className={styles.item}><Text>{t('catalogue.mcp.changed', { name: x.name })}</Text><RiskBadge risk={x.risk} /></li>)}
                {server.pending.removed.map((n) => <li key={`r${n}`}><Text>{t('catalogue.mcp.removed', { name: n })}</Text></li>)}
              </ul>
              {canChange && <span><Button appearance="primary" icon={<CheckmarkRegular />} disabled={accept.isPending} onClick={() => accept.mutate(server)}>{t('catalogue.mcp.accept')}</Button></span>}
            </section>
          )}
        </Card>
      ))}
    </div>
  );
}
