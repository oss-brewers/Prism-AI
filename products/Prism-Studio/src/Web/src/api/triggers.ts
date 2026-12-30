// The triggers' and channels' answers (T9.4, T9.6) as the screens take them: the generated schema types a number as text or a number (the
// server reads either) and a missing value as null; the screens take numbers and leave a missing value out.
import type { components } from './schema.gen';

type Schemas = components['schemas'];

const optional = <K extends string, V>(name: K, value: V | null | undefined): Partial<Record<K, V>> =>
  (value === null || value === undefined ? {} : ({ [name]: value } as Record<K, V>));

/** A schedule's run input as it is kept: a message and, for a flow, the form's fields. */
export interface ScheduleInput {
  text: string;
  fields: Record<string, unknown>;
}

export interface Schedule {
  id: string;
  cron: string;
  timeZone: string;
  input: ScheduleInput;
  /** run_once or skip. */
  onMissed: string;
  enabled: boolean;
  nextDueAt?: string;
  lastFiredAt?: string;
  lastRunId?: string;
  consecutiveFailures: number;
  lastSkippedAt?: string;
  lastError?: string;
  createdAt: string;
  updatedAt: string;
}

function inputOf(value: unknown): ScheduleInput {
  const v = (value ?? {}) as { text?: unknown; fields?: unknown };
  return {
    text: typeof v.text === 'string' ? v.text : '',
    fields: typeof v.fields === 'object' && v.fields !== null && !Array.isArray(v.fields) ? (v.fields as Record<string, unknown>) : {},
  };
}

export function asSchedule(s: Schemas['ScheduleView']): Schedule {
  return {
    id: s.id, cron: s.cron, timeZone: s.timeZone, input: inputOf(s.input), onMissed: s.onMissed, enabled: s.enabled,
    consecutiveFailures: Number(s.consecutiveFailures), createdAt: s.createdAt, updatedAt: s.updatedAt,
    ...optional('nextDueAt', s.nextDueAt), ...optional('lastFiredAt', s.lastFiredAt), ...optional('lastRunId', s.lastRunId),
    ...optional('lastSkippedAt', s.lastSkippedAt), ...optional('lastError', s.lastError),
  };
}

/** The kinds of proof a webhook's call gives (L07, section 7.2). */
export const webhookSecurities = ['hmac', 'token', 'basic', 'jwt', 'none'] as const;
export const webhookMethods = ['POST', 'PUT', 'PATCH', 'DELETE', 'GET'] as const;

export interface Webhook {
  /** The address with its token cut. */
  url: string;
  tokenPrefix: string;
  enabled: boolean;
  methods: string[];
  security: string;
  header?: string;
  username?: string;
  issuer?: string;
  audience?: string;
  allowedAddresses: string[];
  replayWindowSeconds: number;
  /** accepted or result. */
  respond: string;
  resultTimeoutSeconds: number;
  previousSecretExpiresAt?: string;
  createdAt: string;
  updatedAt: string;
  rotatedAt: string;
}

export function asWebhook(w: Schemas['WebhookView']): Webhook {
  return {
    url: w.url, tokenPrefix: w.tokenPrefix, enabled: w.enabled, methods: w.methods, security: w.security, allowedAddresses: w.allowedAddresses,
    replayWindowSeconds: Number(w.replayWindowSeconds), respond: w.respond, resultTimeoutSeconds: Number(w.resultTimeoutSeconds),
    createdAt: w.createdAt, updatedAt: w.updatedAt, rotatedAt: w.rotatedAt,
    ...optional('header', w.header), ...optional('username', w.username), ...optional('issuer', w.issuer), ...optional('audience', w.audience),
    ...optional('previousSecretExpiresAt', w.previousSecretExpiresAt),
  };
}

export interface WebhookCall {
  id: string;
  receivedAt: string;
  method: string;
  sourceAddress?: string;
  status: number;
  /** accepted, completed, refused, unauthorised, replayed, too_large or failed. */
  outcome: string;
  run?: string;
}

export function asWebhookCall(c: Schemas['WebhookCallView']): WebhookCall {
  return {
    id: c.id, receivedAt: c.receivedAt, method: c.method, status: Number(c.status), outcome: c.outcome,
    ...optional('sourceAddress', c.sourceAddress), ...optional('run', c.run),
  };
}

export interface ChannelPlatform {
  id: string;
  displayName: string;
  /** webhook, or long_lived for a platform whose connection Studio holds. */
  transport: string;
  maximumMessageLength: number;
  supportsMarkdown: boolean;
  supportsMessageEdit: boolean;
  supportsButtons: boolean;
  configSchema: Record<string, unknown>;
}

export function asPlatform(p: Schemas['ChannelPlatformView']): ChannelPlatform {
  return {
    id: p.id, displayName: p.displayName, transport: p.transport, maximumMessageLength: Number(p.maximumMessageLength), supportsMarkdown: p.supportsMarkdown,
    supportsMessageEdit: p.supportsMessageEdit, supportsButtons: p.supportsButtons,
    configSchema: typeof p.configSchema === 'object' && p.configSchema !== null ? (p.configSchema as Record<string, unknown>) : {},
  };
}

/** The settings of a platform's schema that go to the secret store: a property with "format": "secret". */
export function secretSettings(schema: Record<string, unknown>): string[] {
  const properties = (schema.properties ?? {}) as Record<string, { format?: unknown }>;
  return Object.entries(properties).filter(([, p]) => p?.format === 'secret').map(([name]) => name);
}

/** The schema without its secret settings, for the fields that are shown and kept. */
export function withoutSecrets(schema: Record<string, unknown>): Record<string, unknown> {
  const secrets = new Set(secretSettings(schema));
  const properties = Object.fromEntries(Object.entries((schema.properties ?? {}) as Record<string, unknown>).filter(([name]) => !secrets.has(name)));
  const required = Array.isArray(schema.required) ? schema.required.filter((r) => !secrets.has(String(r))) : undefined;
  return { ...schema, properties, ...(required ? { required } : {}) };
}

export interface ChannelRuntime {
  /** idle, connected, reconnecting or failed. */
  state: string;
  updatedAt: string;
  lastError?: string;
  connectedAt?: string;
  nextAttemptAt?: string;
}

export interface Channel {
  id: string;
  name: string;
  platform: string;
  app: string;
  settings: Record<string, unknown>;
  enabled: boolean;
  /** mention or all. */
  groupMode: string;
  /** visitor or directory. */
  identity: string;
  secretSettings: string[];
  webhookPath: string;
  runtime: ChannelRuntime;
  createdAt: string;
  updatedAt: string;
}

export function asChannel(c: Schemas['ChannelView']): Channel {
  const r = c.runtime;
  return {
    id: c.id, name: c.name, platform: c.platform, app: c.app, enabled: c.enabled, groupMode: c.groupMode, identity: c.identity,
    settings: typeof c.settings === 'object' && c.settings !== null ? (c.settings as Record<string, unknown>) : {},
    secretSettings: c.secretSettings, webhookPath: c.webhookPath, createdAt: c.createdAt, updatedAt: c.updatedAt,
    runtime: { state: r.state, updatedAt: r.updatedAt, ...optional('lastError', r.lastError), ...optional('connectedAt', r.connectedAt), ...optional('nextAttemptAt', r.nextAttemptAt) },
  };
}
