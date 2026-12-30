// Models (design 12, section 6.9; STU-CAT-1 to STU-CAT-3): connections with Check and a credential that is written and never read back,
// a new connection added to the draft with its API key (moved into the new row's own credential field, then saved with the rest),
// defaults by kind, routes whose fallbacks are reordered by drag, quotas with their use and, for an administrator, the workspace's own cap
// within the operator's (ModelQuotas.tsx, saved on its own), and prices read-only. The settings' version guards
// a concurrent edit: a stale one is refused as "changed elsewhere". The playground sends one prompt to up to four models side by side, each
// streaming with its tokens, cost and time; one failing leaves the others.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AddRegular, DismissRegular, PlayRegular, PlugConnectedRegular } from '@fluentui/react-icons';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api, buildRequest } from '@/api/client';
import { key } from '@/api/keys';
import { useModels } from '@/api/hooks/solutions';
import { asModelSettings } from '@/api/models';
import type { ModelEntry, ModelSettings } from '@/api/pending';
import { formatCurrency, formatDuration, formatNumber } from '@/lib/format';
import { isActive } from '@/lib/runState';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { useRunStream } from '@/lib/useRunStream';
import { MarkdownView } from '@/ui/MarkdownView';
import { Button, Caption1, Card, Checkbox, Field, Input, makeStyles, ProgressBar, Select, Subtitle2, Text, Textarea, tokens, Tooltip } from '@/ui/primitives';
import { SortableList } from '@/ui/SortableList';
import { ErrorState, SkeletonBlock } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { QuotaEditor } from './ModelQuotas';

const useStyles = makeStyles({
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(360px, 1fr))', alignItems: 'start' },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap' },
  grow: { flexGrow: 1 },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  muted: { color: tokens.colorNeutralForeground3 },
  table: { borderCollapse: 'collapse', width: '100%', '& th, & td': { textAlign: 'start', padding: `${tokens.spacingVerticalXXS} ${tokens.spacingHorizontalS}`, borderBottom: `1px solid ${tokens.colorNeutralStroke2}` } },
  actions: { display: 'flex', gap: tokens.spacingHorizontalS, marginBlockStart: tokens.spacingVerticalL },
  columns: { display: 'grid', gap: tokens.spacingHorizontalM, gridTemplateColumns: 'repeat(auto-fit, minmax(240px, 1fr))', marginBlockStart: tokens.spacingVerticalM },
  column: { display: 'grid', gap: tokens.spacingVerticalS, alignContent: 'start', minHeight: '160px' },
});

type Draft = Pick<ModelSettings, 'connections' | 'defaults' | 'routes'>;
const kindsWithDefaults = ['chat', 'embedding'] as const;

// The providers Prism Gateway knows; the keyed ones need an API key, the others take one only if their endpoint asks for it.
const providers = ['openai', 'anthropic', 'ollama', 'openai-compatible'] as const;
type Provider = (typeof providers)[number];
const keyed: ReadonlySet<string> = new Set<string>(['openai', 'anthropic']);
// The server's rule for a connection's name (ModelSettingsService.ConnectionName).
const connectionName = /^[a-z][a-z0-9-]{0,47}$/;

interface NewConnection { name: string; provider: Provider; endpoint: string; allowInsecureTransport: boolean }

// The providers' own addresses (Prism Gateway's defaults). One typed in is dropped: the connection then uses the provider's address without
// naming one, since a deployment without an endpoint guard refuses every address a workspace names, even the provider's own.
const providerAddresses: Readonly<Record<string, readonly string[]>> = {
  openai: ['https://api.openai.com', 'https://api.openai.com/v1'],
  anthropic: ['https://api.anthropic.com', 'https://api.anthropic.com/v1'],
};

export function isProviderAddress(provider: string, address: string): boolean {
  const bare = address.trim().replace(/\/+$/, '').toLowerCase();
  return (providerAddresses[provider] ?? []).includes(bare);
}

function isWebAddress(text: string): boolean {
  try {
    const url = new URL(text);
    return url.protocol === 'http:' || url.protocol === 'https:';
  } catch {
    return false;
  }
}

// A connection to add: checked here as the server checks it, then put in the draft. Its API key is typed in an uncontrolled field and handed
// over once, into the new row's own credential field, so that it is never held in state and is still read only when saving (L10, section 12).
function AddConnection({ taken, onAdd }: { taken: readonly string[]; onAdd: (connection: NewConnection, credential: string) => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [open, setOpen] = useState(false);
  const [provider, setProvider] = useState<Provider>('openai');
  const [name, setName] = useState<string | null>(null);
  const [endpoint, setEndpoint] = useState('');
  const [plain, setPlain] = useState(false);
  const [tried, setTried] = useState(false);
  const [keyMissing, setKeyMissing] = useState(false);
  const credentialField = useRef<HTMLInputElement | null>(null);
  // The name follows the provider until it is typed.
  const chosen = (name ?? provider).trim();
  const address = endpoint.trim();
  const isPlain = /^http:\/\//i.test(address);
  const nameError = !connectionName.test(chosen) ? t('catalogue.models.nameRule')
    : taken.includes(chosen) ? t('catalogue.models.nameTaken', { name: chosen }) : undefined;
  const endpointError = address === '' ? (provider === 'openai-compatible' ? t('catalogue.models.endpointRequired') : undefined)
    : !isWebAddress(address) ? t('catalogue.models.endpointRule')
      : isPlain && !plain ? t('catalogue.models.endpointPlain') : undefined;
  const close = () => {
    if (credentialField.current) credentialField.current.value = '';
    setOpen(false); setProvider('openai'); setName(null); setEndpoint(''); setPlain(false); setTried(false); setKeyMissing(false);
  };
  const add = () => {
    const credential = provider === 'ollama' ? '' : (credentialField.current?.value ?? '');
    const missing = keyed.has(provider) && credential === '';
    setTried(true);
    setKeyMissing(missing);
    if (nameError || endpointError || missing) return;
    onAdd({ name: chosen, provider, endpoint: isProviderAddress(provider, address) ? '' : address, allowInsecureTransport: isPlain && plain }, credential);
    close();
  };

  if (!open) return <div><Button icon={<AddRegular />} onClick={() => setOpen(true)}>{t('catalogue.models.addConnection')}</Button></div>;
  return (
    // Not a form of its own (it sits in the settings' form): Enter in a field adds the connection instead of saving the settings.
    <div className={styles.card} role="group" aria-label={t('catalogue.models.newConnection')}
      onKeyDown={(e) => { if (e.key === 'Enter' && e.target instanceof HTMLInputElement && e.target.type !== 'checkbox') { e.preventDefault(); add(); } }}>
      <Subtitle2 as="h3">{t('catalogue.models.newConnection')}</Subtitle2>
      <Field label={t('catalogue.models.provider')}>
        <Select value={provider} onChange={(_, d) => setProvider(d.value as Provider)}>
          {providers.map((p) => <option key={p} value={p}>{t(`catalogue.models.providers.${p}`)}</option>)}
        </Select>
      </Field>
      <Field label={t('catalogue.models.name')} hint={t('catalogue.models.nameHint')} validationMessage={tried ? nameError ?? null : null}>
        <Input value={name ?? provider} onChange={(_, d) => setName(d.value)} />
      </Field>
      <Field label={t('catalogue.models.endpoint')} validationMessage={tried ? endpointError ?? null : null}
        hint={provider === 'openai-compatible' ? t('catalogue.models.endpointHintRequired') : t('catalogue.models.endpointHintDefault')}>
        <Input type="url" value={endpoint} placeholder={provider === 'ollama' ? 'http://host.docker.internal:11434/' : undefined} onChange={(_, d) => setEndpoint(d.value)} />
      </Field>
      {provider !== 'ollama' && (
        <Field label={t('catalogue.models.apiKey')} required={keyed.has(provider)} validationMessage={tried && keyMissing ? t('catalogue.models.apiKeyRequired') : null}
          hint={keyed.has(provider) ? t('catalogue.models.apiKeyHint') : t('catalogue.models.apiKeyOptional')}>
          <input ref={credentialField} type="password" autoComplete="off" aria-label={t('catalogue.models.apiKey')} aria-required={keyed.has(provider)}
            onChange={() => { if (keyMissing) setKeyMissing(false); }}
            style={{ padding: '6px 8px', border: `1px solid ${tokens.colorNeutralStroke1}`, borderRadius: 4 }} />
        </Field>
      )}
      {isPlain && <Checkbox checked={plain} onChange={(_, d) => setPlain(d.checked === true)} label={t('catalogue.models.allowPlain')} />}
      <div className={styles.row}>
        <Button appearance="primary" icon={<AddRegular />} onClick={add}>{t('catalogue.models.addTheConnection')}</Button>
        <Button onClick={close}>{t('catalogue.models.cancel')}</Button>
      </div>
    </div>
  );
}

export function ModelSettingsPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canChange = atLeast(workspace.role, 'admin');
  const settings = useQuery({
    queryKey: key(ws, 'models', 'settings'),
    queryFn: async ({ signal }) => asModelSettings((await api.GET('/api/v1/workspaces/{workspace}/models/settings', { signal, params: { path: { workspace: ws } } })).data!),
  });
  const models = useModels(ws);
  const [draft, setDraft] = useState<Draft | null>(null);
  const [checks, setChecks] = useState<Record<string, { ok: boolean; text: string }>>({});
  const [adding, setAdding] = useState<Record<string, string>>({});
  // Credentials are typed into uncontrolled fields and read only when saving: they are never held in state (L10, section 12).
  const credentialFields = useRef<Record<string, HTMLInputElement | null>>({});
  // The API key of a connection just added, handed to its row's credential field when that first renders, and dropped there.
  const handedOver = useRef<Record<string, string>>({});
  const current: Draft | null = draft ?? (settings.data ? { connections: settings.data.connections, defaults: settings.data.defaults, routes: settings.data.routes } : null);

  const save = useMutation({
    mutationFn: async () => {
      const connections = current!.connections.map((c) => {
        const typed = credentialFields.current[c.name]?.value ?? '';
        return {
          name: c.name, provider: c.provider, endpoint: c.endpoint, ...(typed ? { credential: typed } : {}),
          ...(c.allowInsecureTransport !== undefined ? { allowInsecureTransport: c.allowInsecureTransport } : {}),
        };
      });
      return asModelSettings((await api.PUT('/api/v1/workspaces/{workspace}/models/settings', {
        params: { path: { workspace: ws } }, body: { version: settings.data!.version, connections, defaults: current!.defaults, routes: current!.routes },
      })).data!);
    },
    onSuccess: (saved) => {
      for (const field of Object.values(credentialFields.current)) if (field) field.value = '';
      client.setQueryData(key(ws, 'models', 'settings'), saved);
      setDraft(null);
      notify.success(t('catalogue.models.saved'));
    },
  });
  const check = async (name: string) => {
    const r = (await api.POST('/api/v1/workspaces/{workspace}/models/connections/{name}:check', { params: { path: { workspace: ws, name } } })).data!;
    setChecks((c) => ({ ...c, [name]: { ok: r.ok, text: r.ok ? t('catalogue.models.checkOk', { ms: r.latencyMs ?? 0 }) : (r.message ?? t('catalogue.models.checkFailed')) } }));
  };

  if (settings.error) return <ErrorState error={settings.error} onRetry={() => void settings.refetch()} />;
  if (!current || !settings.data) return <SkeletonBlock lines={6} label={t('app.loading')} />;
  const change = (next: Partial<Draft>) => setDraft({ ...current, ...next });
  const modelOptions: readonly ModelEntry[] = models.data?.items ?? [];
  const nameOf = (id: string) => modelOptions.find((m) => m.id === id)?.name ?? id;
  const saved = new Set(settings.data.connections.map((c) => c.name));
  const addConnection = (c: NewConnection, credential: string) => {
    if (credential) handedOver.current[c.name] = credential;
    change({ connections: [...current.connections, { ...c, credentialSet: false }] });
  };
  // Only a connection not yet saved is removed here: a saved one may be what agents and apps call.
  const removeConnection = (name: string) => {
    delete credentialFields.current[name];
    delete handedOver.current[name];
    change({ connections: current.connections.filter((x) => x.name !== name) });
  };

  return (
    <form onSubmit={(e) => { e.preventDefault(); save.mutate(); }}>
      <div className={styles.grid}>
        <Card className={styles.card}>
          <Subtitle2 as="h2">{t('catalogue.models.connections')}</Subtitle2>
          <ul className={styles.list} aria-label={t('catalogue.models.connections')}>
            {current.connections.map((c, i) => (
              <li key={c.name}>
                <div className={styles.card} role="group" aria-label={c.name}>
                <div className={styles.row}>
                  <Text weight="semibold" className={styles.grow}>{c.name} · {c.provider}</Text>
                  {saved.has(c.name)
                    ? <Button size="small" icon={<PlugConnectedRegular />} onClick={() => void check(c.name)}>{t('catalogue.models.check')}</Button>
                    : <Button size="small" appearance="subtle" icon={<DismissRegular />} onClick={() => removeConnection(c.name)}>{t('catalogue.models.removeNew')}</Button>}
                </div>
                {!saved.has(c.name) && <Caption1 className={styles.muted}>{t('catalogue.models.notSaved')}</Caption1>}
                {checks[c.name] && <Caption1 role="status" style={{ color: checks[c.name]!.ok ? tokens.colorPaletteGreenForeground1 : tokens.colorPaletteRedForeground1 }}>{checks[c.name]!.text}</Caption1>}
                <Field label={t('catalogue.models.endpoint')}>
                  <Input value={c.endpoint} disabled={!canChange} onChange={(_, d) => change({ connections: current.connections.map((x, j) => (j === i ? { ...x, endpoint: d.value } : x)) })} />
                </Field>
                <Field label={c.credentialSet ? t('catalogue.models.replaceCredential') : t('catalogue.models.setCredential')} hint={c.credentialSet ? t('catalogue.models.credentialIsSet') : t('catalogue.models.credentialNotSet')}>
                  <input ref={(el) => {
                    credentialFields.current[c.name] = el;
                    if (el && handedOver.current[c.name] !== undefined) { el.value = handedOver.current[c.name]!; delete handedOver.current[c.name]; }
                  }} type="password" autoComplete="off" disabled={!canChange}
                    aria-label={c.credentialSet ? t('catalogue.models.replaceCredentialOf', { name: c.name }) : t('catalogue.models.setCredentialOf', { name: c.name })}
                    style={{ padding: '6px 8px', border: `1px solid ${tokens.colorNeutralStroke1}`, borderRadius: 4 }} onChange={() => { if (!draft) setDraft(current); }} />
                </Field>
                </div>
              </li>
            ))}
          </ul>
          {current.connections.length === 0 && <Caption1 className={styles.muted}>{t('catalogue.models.noConnections')}</Caption1>}
          {canChange && <AddConnection taken={current.connections.map((c) => c.name)} onAdd={addConnection} />}
        </Card>
        <Card className={styles.card}>
          <Subtitle2 as="h2">{t('catalogue.models.defaults')}</Subtitle2>
          {kindsWithDefaults.map((k) => (
            <Field key={k} label={t(`catalogue.models.defaultFor.${k}`)}>
              <Select value={current.defaults[k] ?? ''} disabled={!canChange} onChange={(_, d) => change({ defaults: { ...current.defaults, [k]: d.value } })}>
                <option value="">{t('catalogue.models.none')}</option>
                {modelOptions.map((m) => <option key={m.id} value={m.id}>{m.name}</option>)}
              </Select>
            </Field>
          ))}
          <Subtitle2 as="h2">{t('catalogue.models.routes')}</Subtitle2>
          {current.routes.map((route, r) => (
            <div key={route.name} className={styles.card}>
              <Text weight="semibold">{route.name}</Text>
              <SortableList label={t('catalogue.models.fallbacksOf', { name: route.name })} items={route.models} getId={(m) => m} getLabel={nameOf} disabled={!canChange}
                renderItem={(m, index) => <Text>{index === 0 ? t('catalogue.models.first', { name: nameOf(m) }) : t('catalogue.models.then', { name: nameOf(m) })}</Text>}
                onMove={(from, to) => {
                  const list = [...route.models];
                  const [moved] = list.splice(from, 1);
                  list.splice(to, 0, moved!);
                  change({ routes: current.routes.map((x, j) => (j === r ? { ...x, models: list } : x)) });
                }}
                itemActions={(m) => [{ id: 'remove', label: t('catalogue.models.removeFallback'), danger: true, onSelect: () => change({ routes: current.routes.map((x, j) => (j === r ? { ...x, models: x.models.filter((y) => y !== m) } : x)) }) }]} />
              {canChange && (
                <div className={styles.row}>
                  <Select aria-label={t('catalogue.models.addFallbackTo', { name: route.name })} value={adding[route.name] ?? ''} onChange={(_, d) => setAdding((a) => ({ ...a, [route.name]: d.value }))}>
                    <option value="">{t('catalogue.models.chooseModel')}</option>
                    {modelOptions.filter((m) => !route.models.includes(m.id)).map((m) => <option key={m.id} value={m.id}>{m.name}</option>)}
                  </Select>
                  <Button size="small" icon={<AddRegular />} disabled={!adding[route.name]}
                    onClick={() => { change({ routes: current.routes.map((x, j) => (j === r ? { ...x, models: [...x.models, adding[route.name]!] } : x)) }); setAdding((a) => ({ ...a, [route.name]: '' })); }}>
                    {t('catalogue.models.addFallback')}
                  </Button>
                </div>
              )}
            </div>
          ))}
        </Card>
        <Card className={styles.card}>
          <Subtitle2 as="h2">{t('catalogue.models.quotas')}</Subtitle2>
          {settings.data.quotas.map((q) => (
            <div key={q.name}>
              <Caption1>{q.name}: {q.unit.length === 3 ? `${formatCurrency(q.used, q.unit)} / ${formatCurrency(q.limit, q.unit)}` : `${formatNumber(q.used)} / ${formatNumber(q.limit)} ${q.unit}`}</Caption1>
              <ProgressBar value={Math.min(1, q.used / q.limit)} max={1} color={q.used / q.limit > 0.9 ? 'error' : 'brand'} aria-label={q.name} />
            </div>
          ))}
          {canChange && <QuotaEditor ws={ws} />}
          <Subtitle2 as="h2">{t('catalogue.models.prices')}</Subtitle2>
          <table className={styles.table} aria-label={t('catalogue.models.prices')}>
            <thead><tr><th>{t('catalogue.models.model')}</th><th>{t('catalogue.models.typicalCall')}</th></tr></thead>
            <tbody>{modelOptions.map((m) => <tr key={m.id}><td>{m.name}</td><td>{m.typicalCall ? formatCurrency(m.typicalCall.cost, m.typicalCall.currency) : '—'}</td></tr>)}</tbody>
          </table>
        </Card>
      </div>
      {save.error && <ErrorState error={save.error} compact onRetry={() => { void settings.refetch(); setDraft(null); save.reset(); }} />}
      {canChange && (
        <div className={styles.actions}>
          <Button type="submit" appearance="primary" disabled={!draft || save.isPending}>{t('catalogue.models.save')}</Button>
          <Button disabled={!draft} onClick={() => { setDraft(null); for (const f of Object.values(credentialFields.current)) if (f) f.value = ''; }}>{t('catalogue.models.discard')}</Button>
        </div>
      )}
    </form>
  );
}

const maxColumns = 4;

function Column({ ws, model, models, request, onModel, onRemove }: {
  ws: string; model: string; models: readonly ModelEntry[]; request: { id: number; prompt: string } | null;
  onModel: (id: string) => void; onRemove?: (() => void) | undefined;
}) {
  const { t } = useTranslation();
  const styles = useStyles();
  const stream = useRunStream();
  const { state } = stream;
  const start = stream.start;
  useEffect(() => {
    if (!request || !model) return;
    start(() => buildRequest(`/api/v1/workspaces/${encodeURIComponent(ws)}/playground/completions`, {
      method: 'POST', headers: { 'Content-Type': 'application/json', Accept: 'text/event-stream' },
      body: JSON.stringify({ model, messages: [{ role: 'user', content: request.prompt }] }),
    }));
  // A new request starts the column again; the model is read when it starts.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [request?.id]);
  const done = state.events.find((e) => e.event === 'run.completed');
  const ms = typeof done?.data.durationMs === 'number' ? done.data.durationMs : undefined;
  const name = models.find((m) => m.id === model)?.name ?? model;
  return (
    <Card className={styles.column} role="region" aria-label={t('catalogue.playground.column', { name })}>
      <div className={styles.row}>
        <Select className={styles.grow} aria-label={t('catalogue.playground.model')} value={model} onChange={(_, d) => onModel(d.value)} disabled={isActive(state)}>
          {models.map((m) => <option key={m.id} value={m.id}>{m.name}</option>)}
        </Select>
        {onRemove && <Tooltip content={t('catalogue.playground.remove', { name })} relationship="label"><Button appearance="subtle" icon={<DismissRegular />} onClick={onRemove} /></Tooltip>}
      </div>
      {stream.failure !== null ? <ErrorState error={stream.failure} compact /> : state.status === 'idle' ? <Caption1 className={styles.muted}>{t('catalogue.playground.ready')}</Caption1> : (
        <>
          <MarkdownView>{state.content || '…'}</MarkdownView>
          {!isActive(state) && (
            <Caption1 aria-label={t('catalogue.playground.figures')}>
              {state.usage ? t('catalogue.playground.tokens', { input: formatNumber(state.usage.inputTokens), output: formatNumber(state.usage.outputTokens) }) : ''}
              {state.usage?.cost !== undefined ? ` · ${formatNumber(state.usage.cost, { style: 'currency', currency: state.usage.currency ?? 'GBP', maximumFractionDigits: 4 })}` : ''}
              {ms !== undefined ? ` · ${formatDuration(ms)}` : ''}
            </Caption1>
          )}
          {state.error && !stream.failure && <Caption1 role="alert">{state.error.message || t('catalogue.playground.failed')}</Caption1>}
        </>
      )}
    </Card>
  );
}

export function Playground() {
  const { t } = useTranslation();
  const styles = useStyles();
  const ws = useRequiredWorkspace().slug;
  const models = useModels(ws);
  const list = models.data?.items ?? [];
  const [picked, setPicked] = useState<string[] | null>(null);
  const columns = picked ?? list.slice(0, 2).map((m) => m.id);
  const [prompt, setPrompt] = useState('');
  const [request, setRequest] = useState<{ id: number; prompt: string } | null>(null);
  if (models.isPending) return <SkeletonBlock lines={4} label={t('app.loading')} />;
  return (
    <div>
      <form onSubmit={(e) => { e.preventDefault(); if (prompt.trim()) setRequest((r) => ({ id: (r?.id ?? 0) + 1, prompt: prompt.trim() })); }}>
        <Field label={t('catalogue.playground.prompt')}>
          <Textarea value={prompt} onChange={(_, d) => setPrompt(d.value)} rows={3} />
        </Field>
        <div className={styles.actions}>
          <Button type="submit" appearance="primary" icon={<PlayRegular />} disabled={prompt.trim() === '' || columns.length === 0}>{t('catalogue.playground.run')}</Button>
          <Button icon={<AddRegular />} disabled={columns.length >= maxColumns} onClick={() => setPicked([...columns, list.find((m) => !columns.includes(m.id))?.id ?? list[0]?.id ?? ''])}>{t('catalogue.playground.addModel')}</Button>
        </div>
      </form>
      <div className={styles.columns}>
        {columns.map((model, i) => (
          <Column key={`${i}`} ws={ws} model={model} models={list} request={request}
            onModel={(id) => setPicked(columns.map((m, j) => (j === i ? id : m)))}
            onRemove={columns.length > 1 ? () => setPicked(columns.filter((_, j) => j !== i)) : undefined} />
        ))}
      </div>
    </div>
  );
}

