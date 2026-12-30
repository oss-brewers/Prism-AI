// The Catalogue's tools (T8.2) as the client's screens have them: the generated schema types a number as text or a number, and a missing value
// as null; the screens take numbers and leave a missing value out.
import type { components } from './schema.gen';

type Schemas = components['schemas'];

export type Risk = 'ReadOnly' | 'StateChanging' | 'Destructive';

/** A tool of the catalogue (STU-CAT-3): its risk and whether a call waits for approval under the workspace's policy. */
export interface ToolEntry {
  id: string;
  slug: string;
  name: string;
  description?: string;
  risk: Risk | string;
  source: string;
  enabled: boolean;
  builtin: boolean;
  registrationHash: string;
  /** Whether the policy allows it, and the rules it breaks when not. */
  allowed: boolean;
  policyRules: string[];
  /** Whether a call waits for a person under the policy, and the rule that says so. */
  waitsForApproval: boolean;
  approvalRule?: string;
  inputSchema?: Record<string, unknown>;
  request?: { method: string; url: string; headers?: Record<string, string> };
  credential?: string;
}

/** The outcome of trying a tool: never a secret, and at most 2,000 characters of the answer. */
export interface ToolTest {
  succeeded: boolean;
  status?: number;
  result: string;
  durationMs: number;
}

export function asTool(t: Schemas['ToolView']): ToolEntry {
  return {
    id: t.id, slug: t.slug, name: t.name, risk: t.risk, source: t.source, enabled: t.enabled, builtin: t.builtin, registrationHash: t.registrationHash,
    allowed: t.allowed ?? true, policyRules: t.policyRules ?? [], waitsForApproval: t.waitsForApproval ?? false,
    ...(t.description ? { description: t.description } : {}),
    ...(t.approvalRule ? { approvalRule: t.approvalRule } : {}),
    ...(t.inputSchema && typeof t.inputSchema === 'object' ? { inputSchema: t.inputSchema as Record<string, unknown> } : {}),
    ...(t.request ? { request: { method: t.request.method, url: t.request.url, ...(t.request.headers ? { headers: t.request.headers } : {}) } } : {}),
    ...(t.credential ? { credential: t.credential } : {}),
  };
}

export function asToolTest(t: Schemas['ToolTestView']): ToolTest {
  return {
    succeeded: t.outcome === 'succeeded', result: t.result, durationMs: Number(t.durationMs),
    ...(t.status !== null && t.status !== undefined ? { status: Number(t.status) } : {}),
  };
}

/** Where a tool's credential goes in its request (the http source's `credentialPlacement`): a bearer token, basic authentication, or a header
 *  or query parameter by name. */
export type CredentialPlacement = { kind: 'bearer' | 'basic' } | { kind: 'header' | 'query'; name: string };

export function parsePlacement(text: unknown): CredentialPlacement {
  if (typeof text !== 'string' || text === '' || text === 'bearer') return { kind: 'bearer' };
  if (text === 'basic') return { kind: 'basic' };
  const [kind, ...rest] = text.split(':');
  return kind === 'header' || kind === 'query' ? { kind, name: rest.join(':') } : { kind: 'bearer' };
}

export function placementText(p: CredentialPlacement): string {
  return p.kind === 'header' || p.kind === 'query' ? `${p.kind}:${p.name}` : p.kind;
}

/** A tool as its page has it: the list's entry with its source settings, where it came from and its descriptor's limits, so that a change sends
 *  the whole registration back (a PUT replaces it). */
export interface ToolDetail extends ToolEntry {
  sharing: string;
  settings: Record<string, unknown>;
  /** Where an imported tool came from: the description, the operation and, where it was recorded, the server it was registered with. */
  origin?: { kind: string; document: string; operation: string; server?: string };
  credentialKind?: string;
  modelName: string;
  timeoutSeconds: number;
  maxResultBytes: number;
  updatedAt?: string;
}

const isRecord = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null && !Array.isArray(v);

export function asToolDetail(t: Schemas['ToolView']): ToolDetail {
  // A row the mock made, or an older host, may leave the descriptor out: the defaults are the server's.
  const descriptor = t.descriptor as Schemas['ToolDescriptorPlan'] | undefined;
  const sharing = t.sharing as string | undefined;
  return {
    ...asTool(t), sharing: sharing ?? 'workspace', settings: isRecord(t.settings) ? t.settings : {},
    modelName: descriptor?.name ?? t.slug.replace(/-/g, '_'),
    timeoutSeconds: Number(descriptor?.timeoutSeconds ?? 60), maxResultBytes: Number(descriptor?.maxResultBytes ?? 65536),
    ...(t.origin ? { origin: { kind: t.origin.kind, document: t.origin.document, operation: t.origin.operation, ...(t.origin.server ? { server: t.origin.server } : {}) } } : {}),
    ...(t.credentialKind ? { credentialKind: t.credentialKind } : {}),
    ...(t.updatedAt ? { updatedAt: t.updatedAt } : {}),
  };
}

/** What a tool's page changes; the rest of the registration is sent back as it was. */
export interface ToolChange {
  name: string;
  description: string;
  risk: Risk | string;
  /** An http tool's own request; an imported tool's request comes from its description. */
  request?: { method: string; url: string };
  /** An imported tool's server: one of its description's, or another address in its place. Left out, the tool keeps the one it has. */
  server?: string;
  credential: string;
  placement: CredentialPlacement;
  timeoutSeconds: number;
  inputSchema: Record<string, unknown>;
  sharing: string;
}

/** The body of `PUT /tools/{slug}`: the registration whole, from the tool as read and the page's changes. An imported tool names its description
 *  and operation again, with the server it was registered with or the one the page chose (never the description's first by default); an http
 *  tool its request with the parts the page does not show; another source its settings. */
export function toolBody(tool: ToolDetail, change: ToolChange): Schemas['ToolBody'] {
  const { testArguments, ...settings } = tool.settings;
  const placement = change.credential ? placementText(change.placement) : undefined;
  const common: Schemas['ToolBody'] = {
    name: change.name.trim(), description: change.description, risk: change.risk, modelName: tool.modelName, timeoutSeconds: change.timeoutSeconds,
    maxResultBytes: tool.maxResultBytes, inputSchema: change.inputSchema, credential: change.credential || null, sharing: change.sharing,
    ...(isRecord(testArguments) ? { testArguments } : {}),
  };
  if (tool.origin?.kind === 'openapi') {
    const server = change.server?.trim() || tool.origin.server;
    return {
      ...common, source: 'openapi', document: tool.origin.document, operation: tool.origin.operation, ...(server ? { server } : {}),
      ...(placement ? { request: { credentialPlacement: placement } } : {}),
    };
  }
  if (tool.source === 'http') {
    const text = (name: string) => { const v = settings[name]; return typeof v === 'string' ? v : undefined; };
    const map = (name: string) => { const v = settings[name]; return isRecord(v) ? v as Record<string, string> : undefined; };
    const query = map('query');
    const headers = map('headers') ?? tool.request?.headers;
    const responsePath = text('responsePath');
    return {
      ...common,
      request: {
        method: change.request?.method ?? text('method') ?? tool.request?.method ?? 'GET', url: change.request?.url ?? text('url') ?? tool.request?.url ?? '',
        ...(query ? { query } : {}), ...(headers ? { headers } : {}), ...(settings.body !== undefined ? { body: settings.body } : {}),
        ...(responsePath ? { responsePath } : {}), ...(placement ? { credentialPlacement: placement } : {}),
      },
    };
  }
  return { ...common, source: tool.source, settings, ...(tool.credentialKind ? { credentialKind: tool.credentialKind } : {}) };
}

/** A tool credential (T8.2): a name, a kind and the parts that are not secret; its value is in the secret store and never read back. */
export interface ToolCredential {
  name: string;
  kind: string;
  publicFields: Record<string, string>;
  createdBy: string;
  createdAt: string;
  updatedAt?: string;
  /** The tools that read it when a design names none. */
  usedBy: string[];
}

export const credentialKinds = ['bearer', 'header', 'query', 'basic', 'oauth2'] as const;

export function asToolCredential(c: Schemas['ToolCredentialView']): ToolCredential {
  return {
    name: c.name, kind: c.kind, publicFields: { ...c.publicFields }, createdBy: c.createdBy, createdAt: c.createdAt, usedBy: [...(c.usedBy ?? [])],
    ...(c.updatedAt ? { updatedAt: c.updatedAt } : {}),
  };
}
