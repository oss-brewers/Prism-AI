import { AgentsError, type Client } from './client';
import type { paths } from './schema.gen';
import type {
  ApprovalQueueItem,
  ApprovalRequestSpec,
  DecisionBody,
  FileRecord,
  Json,
  OperationRecord,
  OperationStarted,
  Page,
  PendingRequest,
  ProposedArguments,
  QuotaLimit,
  RunRecord,
  RunResult,
  RunStatus,
  TenantApprovalPolicy,
  TenantRecord,
  TenantSettings,
  TenantSettingsVersion,
  TenantStatus,
} from './types';

type Method = 'get' | 'post' | 'put' | 'delete';

/** The paths of the committed OpenAPI document that have an operation for the method. */
export type DocumentedPath<M extends Method> = { [P in keyof paths]: NonNullable<paths[P][M]> extends never ? never : P }[keyof paths];

export type RouteSpec = { [M in Method]: readonly [M, DocumentedPath<M>] }[Method];

/** The prefix the routes are mapped under in the committed document; the console replaces it with the host's (config.ts). */
export const DOCUMENT_PREFIX = '/agents-api';

/**
 * Every route the console calls, by the method and the path template of the committed OpenAPI document. The type refuses a route the document
 * does not have, and `client.test.ts` checks the list against the document itself.
 */
export const routes = {
  listRuns: ['get', '/agents-api/runs'],
  getRun: ['get', '/agents-api/runs/{runId}'],
  getResult: ['get', '/agents-api/runs/{runId}/result'],
  events: ['get', '/agents-api/runs/{runId}/events'],
  pending: ['get', '/agents-api/runs/{runId}/pending'],
  listFiles: ['get', '/agents-api/runs/{runId}/files'],
  readFile: ['get', '/agents-api/runs/{runId}/files/{fileId}'],
  cancel: ['post', '/agents-api/runs/{runId}/cancel'],
  suspend: ['post', '/agents-api/runs/{runId}/suspend'],
  resume: ['post', '/agents-api/runs/{runId}/resume'],
  listApprovals: ['get', '/agents-api/approvals'],
  getApproval: ['get', '/agents-api/runs/{runId}/approvals/{requestId}'],
  proposeArguments: ['put', '/agents-api/runs/{runId}/approvals/{requestId}'],
  decide: ['post', '/agents-api/runs/{runId}/approvals/{requestId}'],
  answer: ['post', '/agents-api/runs/{runId}/inputs/{requestId}'],
  readSettings: ['get', '/agents-api/tenant/settings'],
  updateSettings: ['put', '/agents-api/tenant/settings'],
  updateApprovalPolicy: ['put', '/agents-api/tenant/approval-policy'],
  readQuotas: ['get', '/agents-api/tenant/quotas'],
  updateQuotas: ['put', '/agents-api/tenant/quotas'],
  listTenants: ['get', '/agents-api/admin/tenants'],
  listRunsAcrossTenants: ['get', '/agents-api/admin/runs'],
  createTenant: ['post', '/agents-api/admin/tenants/{tenant}'],
  suspendTenant: ['post', '/agents-api/admin/tenants/{tenant}/suspend'],
  resumeTenant: ['post', '/agents-api/admin/tenants/{tenant}/resume'],
  requestDeletion: ['post', '/agents-api/admin/tenants/{tenant}/deletion'],
  withdrawDeletion: ['delete', '/agents-api/admin/tenants/{tenant}/deletion'],
  getOperation: ['get', '/agents-api/admin/tenants/{tenant}/operations/{operationId}'],
  exportTenant: ['get', '/agents-api/admin/tenants/{tenant}/export'],
} as const satisfies Record<string, RouteSpec>;

export type RouteName = keyof typeof routes;

/** The URL of a route under the host's prefix, with its path parameters escaped (a request id's slashes become %2F) and its query. */
export function url(apiBase: string, name: RouteName, params: Record<string, string> = {}, query: Record<string, string | undefined> = {}): string {
  const template = routes[name][1];
  const path = template.slice(DOCUMENT_PREFIX.length).replace(/\{(\w+)\}/g, (_, key: string) => {
    const value = params[key];
    if (value === undefined) throw new Error(`The route ${name} needs '${key}'.`);
    return encodeURIComponent(value);
  });
  const search = new URLSearchParams();
  for (const [key, value] of Object.entries(query)) if (value !== undefined && value !== '') search.set(key, value);
  const text = search.toString();
  return `${apiBase}${path}${text ? `?${text}` : ''}`;
}

export interface RunFilter {
  status?: RunStatus | '';
  agent?: string;
  session?: string;
  limit?: number;
  cursor?: string | null;
}

export interface AcrossTenantsFilter {
  tenant?: string;
  status?: RunStatus | '';
  agent?: string;
  inFlight?: boolean;
  limit?: number;
  cursor?: string | null;
}

const json = (body: unknown): RequestInit => ({ headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
const opts = (signal?: AbortSignal): RequestInit => (signal ? { signal } : {});

/** The routes of the server package (design 11, sections 9 and 9.1), over one client. */
export function createAgentsApi(client: Client, apiBase: string) {
  const call = async <T>(name: RouteName, params: Record<string, string>, init: RequestInit = {}, query: Record<string, string | undefined> = {}): Promise<T> => {
    const response = await client(url(apiBase, name, params, query), { ...init, method: routes[name][0].toUpperCase() });
    if (response.status === 204 || response.status === 202 && !response.headers.get('Content-Type')?.includes('json')) return undefined as T;
    const text = await response.text();
    return (text ? JSON.parse(text) : undefined) as T;
  };

  return {
    apiBase,
    client,

    listRuns: (filter: RunFilter, signal?: AbortSignal) =>
      call<Page<RunRecord>>('listRuns', {}, opts(signal), {
        status: filter.status || undefined,
        agent: filter.agent?.trim() || undefined,
        session: filter.session?.trim() || undefined,
        limit: String(filter.limit ?? 50),
        cursor: filter.cursor ?? undefined,
      }),
    listRunsAcrossTenants: (filter: AcrossTenantsFilter, signal?: AbortSignal) =>
      call<Page<RunRecord>>('listRunsAcrossTenants', {}, opts(signal), {
        tenant: filter.tenant?.trim() || undefined,
        status: filter.status || undefined,
        agent: filter.agent?.trim() || undefined,
        inFlight: filter.inFlight ? 'true' : undefined,
        limit: String(filter.limit ?? 50),
        cursor: filter.cursor ?? undefined,
      }),
    getRun: (runId: string, signal?: AbortSignal) => call<RunRecord>('getRun', { runId }, opts(signal)),
    getResult: (runId: string, signal?: AbortSignal) => call<RunResult>('getResult', { runId }, opts(signal)),
    pending: async (runId: string, signal?: AbortSignal) => (await call<{ items: PendingRequest[] }>('pending', { runId }, opts(signal))).items,
    listFiles: (runId: string, cursor?: string | null, signal?: AbortSignal) =>
      call<Page<FileRecord>>('listFiles', { runId }, opts(signal), { limit: '50', cursor: cursor ?? undefined }),
    async readFile(runId: string, fileId: string): Promise<Blob> {
      const response = await client(url(apiBase, 'readFile', { runId, fileId }), { headers: { Accept: '*/*' } });
      return response.blob();
    },
    cancel: (runId: string, reason?: string) => call<void>('cancel', { runId }, json({ reason: reason?.trim() || null })),
    suspend: (runId: string, reason?: string) => call<void>('suspend', { runId }, json({ reason: reason?.trim() || null })),
    resume: (runId: string, reason?: string) => call<void>('resume', { runId }, json({ reason: reason?.trim() || null })),

    /** The queue, or null when the run host keeps none (501 `host.not_supported`: the in-process host). */
    async listApprovals(signal?: AbortSignal): Promise<ApprovalQueueItem[] | null> {
      try {
        return (await call<{ items: ApprovalQueueItem[] }>('listApprovals', {}, opts(signal), { limit: '200' })).items;
      } catch (error) {
        if (error instanceof AgentsError && error.isNotSupported) return null;
        throw error;
      }
    },
    getApproval: (runId: string, requestId: string, signal?: AbortSignal) => call<ApprovalRequestSpec>('getApproval', { runId, requestId }, opts(signal)),
    proposeArguments: (runId: string, requestId: string, args: Json) => call<ProposedArguments>('proposeArguments', { runId, requestId }, json(args)),
    decide: (runId: string, requestId: string, body: DecisionBody) => call<void>('decide', { runId, requestId }, json(body)),
    answer: (runId: string, requestId: string, answer: Json) => call<void>('answer', { runId, requestId }, json({ answer })),

    readSettings: (signal?: AbortSignal) => call<TenantSettingsVersion>('readSettings', {}, opts(signal)),
    updateSettings: (settings: TenantSettings, version: number) => call<TenantSettingsVersion>('updateSettings', {}, json({ version, settings })),
    updateApprovalPolicy: (policy: TenantApprovalPolicy) => call<TenantSettingsVersion>('updateApprovalPolicy', {}, json(policy)),
    readQuotas: async (signal?: AbortSignal) => (await call<{ items: QuotaLimit[] }>('readQuotas', {}, opts(signal))).items,
    updateQuotas: (items: QuotaLimit[]) => call<void>('updateQuotas', {}, json({ items })),

    listTenants: (status: TenantStatus | '', cursor?: string | null, signal?: AbortSignal) =>
      call<Page<TenantRecord>>('listTenants', {}, opts(signal), { status: status || undefined, limit: '200', cursor: cursor ?? undefined }),
    createTenant: (tenant: string, displayName: string | null) => call<TenantRecord>('createTenant', { tenant }, json({ displayName })),
    suspendTenant: (tenant: string, reason: string) => call<void>('suspendTenant', { tenant }, json({ reason: reason.trim() || null })),
    resumeTenant: (tenant: string) => call<void>('resumeTenant', { tenant }),
    requestDeletion: (tenant: string) => call<OperationStarted>('requestDeletion', { tenant }),
    withdrawDeletion: (tenant: string) => call<void>('withdrawDeletion', { tenant }),
    getOperation: (tenant: string, operationId: string, signal?: AbortSignal) => call<OperationRecord>('getOperation', { tenant, operationId }, opts(signal)),
    async exportTenant(tenant: string): Promise<{ blob: Blob; fileName: string; operation: string | null }> {
      const response = await client(url(apiBase, 'exportTenant', { tenant }), { headers: { Accept: 'application/zip' } });
      const disposition = response.headers.get('Content-Disposition') ?? '';
      const match = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(disposition);
      return { blob: await response.blob(), fileName: match?.[1] ? decodeURIComponent(match[1]) : `${tenant}.zip`, operation: response.headers.get('Prism-Operation') };
    },
  };
}

export type AgentsApi = ReturnType<typeof createAgentsApi>;
