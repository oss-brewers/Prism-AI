import type { components } from '@prismrag/client';

import { api } from './client';
import { useApiMutation, useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type AdminUser = Schemas['AdminUserResponse'];
export type AdminUserPage = Schemas['AdminUserPage'];
export type AdminWorkspace = Schemas['AdminWorkspaceResponse'];
export type AdminWorkspacePage = Schemas['AdminWorkspacePage'];
export type CreateUserRequest = Schemas['CreateUserRequest'];
export type SystemStatus = Schemas['SystemStatusResponse'];
export type DependencyStatus = Schemas['DependencyStatus'];
export type HostStatus = Schemas['HostStatus'];
export type QueueStatus = Schemas['QueueStatus'];
export type ActiveWork = Schemas['ActiveWorkStatus'];
export type RuntimeSetting = Schemas['SettingResponse'];
export type PluginEntry = Schemas['PluginInventoryEntry'];
export type DeadLetter = Schemas['DeadLetterResponse'];
export type DeadLetterPage = Schemas['DeadLetterPage'];
export type AuditEvent = Schemas['AuditEventResponse'];
export type SandboxProvider = Schemas['SandboxProviderResponse'];
export type SandboxConfiguration = Schemas['SandboxConfigurationResponse'];
export type SandboxTest = Schemas['SandboxTestResponse'];

/** The keys of the administration pages' server state. */
export const adminKeys = {
  users: (search: string, status: string, cursor: string | undefined) =>
    ['admin', 'users', search, status, cursor ?? ''] as const,
  allUsers: ['admin', 'users'] as const,
  workspaces: (search: string, cursor: string | undefined) => ['admin', 'workspaces', search, cursor ?? ''] as const,
  allWorkspaces: ['admin', 'workspaces'] as const,
  status: ['admin', 'status'] as const,
  settings: ['admin', 'settings'] as const,
  plugins: ['admin', 'plugins'] as const,
  deadLetters: (queue: string) => ['admin', 'jobs', queue] as const,
  allDeadLetters: ['admin', 'jobs'] as const,
  audit: (filter: AuditFilter) => ['admin', 'audit', filter] as const,
  sandbox: ['admin', 'sandbox'] as const,
  sandboxProviders: ['admin', 'sandbox', 'providers'] as const,
};

/** What the audit log viewer filters by. */
export interface AuditFilter {
  readonly action: string;
  readonly workspace: string;
  readonly from: string;
  readonly to: string;
}

/** Every account of the platform, a page at a time (FR-ADM-001). */
export function useAdminUsers(search: string, status: string, cursor: string | undefined) {
  return useApiQuery<AdminUserPage>(adminKeys.users(search, status, cursor), async () => {
    const query = {
      limit: 50,
      ...(search ? { search } : {}),
      ...(status ? { status } : {}),
      ...(cursor ? { cursor } : {}),
    };
    return (await api.GET('/api/v1/admin/users', { params: { query } })).data ?? { items: [], nextCursor: null };
  });
}

export function useCreateUser() {
  return useApiMutation(
    async (request: CreateUserRequest) => (await api.POST('/api/v1/admin/users', { body: request })).data,
    [adminKeys.allUsers],
  );
}

/** The changes an administrator makes to a user. */
export type UserAction = 'activate' | 'deactivate' | 'grant' | 'revoke' | 'delete' | 'resetMfa';

export function useUserAction() {
  return useApiMutation(
    async ({ user, action }: { user: string; action: UserAction }) => {
      const path = { params: { path: { userId: user } } };
      switch (action) {
        case 'activate':
          await api.POST('/api/v1/admin/users/{userId}/activate', path);
          break;
        case 'deactivate':
          await api.POST('/api/v1/admin/users/{userId}/deactivate', path);
          break;
        case 'grant':
          await api.PUT('/api/v1/admin/users/{userId}/platform-admin', path);
          break;
        case 'revoke':
          await api.DELETE('/api/v1/admin/users/{userId}/platform-admin', path);
          break;
        case 'delete':
          await api.DELETE('/api/v1/admin/users/{userId}', path);
          break;
        case 'resetMfa':
          await api.DELETE('/api/v1/admin/users/{userId}/mfa', path);
          break;
      }
    },
    [adminKeys.allUsers],
  );
}

export function useResetUserPassword() {
  return useApiMutation(async ({ user, newPassword }: { user: string; newPassword: string }) => {
    await api.POST('/api/v1/admin/users/{userId}/password', {
      params: { path: { userId: user } },
      body: { newPassword },
    });
  });
}

/** Every workspace of the platform, a page at a time (FR-ADM-001). */
export function useAdminWorkspaces(search: string, cursor: string | undefined) {
  return useApiQuery<AdminWorkspacePage>(adminKeys.workspaces(search, cursor), async () => {
    const query = { limit: 50, ...(search ? { search } : {}), ...(cursor ? { cursor } : {}) };
    return (await api.GET('/api/v1/admin/workspaces', { params: { query } })).data ?? { items: [], nextCursor: null };
  });
}

export function useDeleteWorkspaceAsAdmin() {
  return useApiMutation(
    async (workspace: string) => {
      await api.DELETE('/api/v1/admin/workspaces/{workspaceId}', { params: { path: { workspaceId: workspace } } });
    },
    [adminKeys.allWorkspaces],
  );
}

/** The system status (FR-ADM-002), read again every 15 seconds while the page is open. */
export function useSystemStatus() {
  return useApiQuery<SystemStatus | undefined>(
    adminKeys.status,
    async () => (await api.GET('/api/v1/admin/status')).data,
  );
}

/** The runtime settings catalogue (FR-ADM-003). */
export function useRuntimeSettings() {
  return useApiQuery<RuntimeSetting[]>(
    adminKeys.settings,
    async () => (await api.GET('/api/v1/admin/settings')).data ?? [],
  );
}

export function useSetSetting() {
  return useApiMutation(
    async ({ name, value }: { name: string; value: unknown }) => {
      await api.PUT('/api/v1/admin/settings/{name}', { params: { path: { name } }, body: { value } });
    },
    [adminKeys.settings],
  );
}

export function useResetSetting() {
  return useApiMutation(
    async (name: string) => {
      await api.DELETE('/api/v1/admin/settings/{name}', { params: { path: { name } } });
    },
    [adminKeys.settings],
  );
}

/** The plugin inventory (FR-ADM-005). */
export function usePlugins() {
  return useApiQuery<PluginEntry[]>(adminKeys.plugins, async () => (await api.GET('/api/v1/admin/plugins')).data ?? []);
}

/** The jobs the queue gave up on (NFR-AVAIL-009). */
export function useDeadLetters(queue: string) {
  return useApiQuery<DeadLetterPage>(adminKeys.deadLetters(queue), async () => {
    const query = { limit: 100, ...(queue ? { queue } : {}) };
    return (
      (await api.GET('/api/v1/admin/jobs/dead-letters', { params: { query } })).data ?? {
        supported: false,
        items: [],
        nextCursor: null,
      }
    );
  });
}

export function useDeadLetterAction() {
  return useApiMutation(
    async ({ id, action }: { id: string; action: 'redrive' | 'discard' }) => {
      const path = { params: { path: { deadLetterId: id } } };
      if (action === 'redrive') {
        await api.POST('/api/v1/admin/jobs/dead-letters/{deadLetterId}/redrive', path);
      } else {
        await api.DELETE('/api/v1/admin/jobs/dead-letters/{deadLetterId}', path);
      }
    },
    [adminKeys.allDeadLetters, adminKeys.status],
  );
}

function auditQuery(filter: AuditFilter) {
  return {
    ...(filter.action ? { action: filter.action } : {}),
    ...(filter.workspace ? { workspace: filter.workspace } : {}),
    ...(filter.from ? { from: new Date(filter.from).toISOString() } : {}),
    ...(filter.to ? { to: new Date(filter.to).toISOString() } : {}),
  };
}

/** The audit log, newest first, filtered (FR-ADM-008). */
export function useAuditEvents(filter: AuditFilter) {
  return useApiQuery<AuditEvent[]>(adminKeys.audit(filter), async () => {
    return (
      (await api.GET('/api/v1/admin/audit', { params: { query: { limit: 200, ...auditQuery(filter) } } })).data ?? []
    );
  });
}

/** The address of the export of the filtered audit log, as JSON lines: every record of the range. */
export function auditExportUrl(filter: AuditFilter): string {
  const query = new URLSearchParams(auditQuery(filter)).toString();
  return `/api/v1/admin/audit/export${query ? `?${query}` : ''}`;
}

/** The code sandbox configuration (FR-ADM-004). */
export function useSandbox() {
  return useApiQuery<SandboxConfiguration | undefined>(
    adminKeys.sandbox,
    async () => (await api.GET('/api/v1/admin/sandbox')).data,
  );
}

export function useSandboxProviders() {
  return useApiQuery<SandboxProvider[]>(
    adminKeys.sandboxProviders,
    async () => (await api.GET('/api/v1/admin/sandbox/providers')).data ?? [],
  );
}

export function useSaveSandbox() {
  return useApiMutation(
    async (request: Schemas['SaveSandboxConfigurationRequest']) =>
      (await api.PUT('/api/v1/admin/sandbox', { body: request })).data,
    [adminKeys.sandbox, adminKeys.sandboxProviders],
  );
}

export function useTestSandbox() {
  return useApiMutation(
    async (request: Schemas['TestSandboxRequest']) =>
      (await api.POST('/api/v1/admin/sandbox:test', { body: request })).data,
  );
}
