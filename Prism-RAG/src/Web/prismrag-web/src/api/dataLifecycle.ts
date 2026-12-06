import type { components } from '@prismrag/client';

import { api } from './client';
import { useApiMutation, useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type UsageReport = Schemas['UsageReportResponse'];
export type UsageLine = Schemas['UsageReportLine'];
export type WorkspaceQuotas = Schemas['WorkspaceQuotasResponse'];
export type Quota = Schemas['QuotaResponse'];
export type RetentionSetting = Schemas['RetentionSettingResponse'];
export type WorkspaceExport = Schemas['WorkspaceExportResponse'];

/** The keys of the usage, quota, retention and export pages' server state, by the workspace they concern. */
export const dataLifecycleKeys = {
  usage: (workspace: string | undefined, from: string, to: string) =>
    ['usage', workspace ?? 'personal', from, to] as const,
  quotas: (workspace: string | undefined) => ['quotas', workspace ?? 'personal'] as const,
  adminQuotas: (workspace: string) => ['admin', 'quotas', workspace] as const,
  retention: (workspace: string | undefined) => ['retention', workspace ?? 'personal'] as const,
  exports: (workspace: string | undefined) => ['exports', workspace ?? 'personal'] as const,
};

/** The workspace's usage over a period (FR-ADM-006): model calls and tokens, documents, pages and storage, by day. */
export function useUsage(workspace: string | undefined, from: string, to: string) {
  return useApiQuery<UsageReport | undefined>(
    dataLifecycleKeys.usage(workspace, from, to),
    async () =>
      (
        await api.GET('/api/v1/workspaces/{workspaceId}/usage', {
          params: { path: { workspaceId: workspace ?? '' }, query: { from, to } },
        })
      ).data,
    workspace !== undefined,
  );
}

/** The address of the usage export as CSV, for a link the browser follows with its session. */
export function usageExportPath(workspace: string, from: string, to: string): string {
  return `/api/v1/workspaces/${encodeURIComponent(workspace)}/usage/export?from=${from}&to=${to}`;
}

/** The workspace's quotas (FR-ADM-007): use, limits and where each stands. */
export function useQuotas(workspace: string | undefined) {
  return useApiQuery<WorkspaceQuotas | undefined>(
    dataLifecycleKeys.quotas(workspace),
    async () =>
      (await api.GET('/api/v1/workspaces/{workspaceId}/quotas', { params: { path: { workspaceId: workspace ?? '' } } }))
        .data,
    workspace !== undefined,
  );
}

/** The quotas of any workspace, for a platform administrator. */
export function useAdminQuotas(workspace: string) {
  return useApiQuery<WorkspaceQuotas | undefined>(
    dataLifecycleKeys.adminQuotas(workspace),
    async () => (await api.GET('/api/v1/admin/quotas/{workspace}', { params: { path: { workspace } } })).data,
    workspace.length > 0,
  );
}

/** Sets a workspace's own limits of a quota, or both null to go back to the platform's defaults. */
export function useSetQuota(workspace: string) {
  return useApiMutation(
    async ({ kind, softLimit, hardLimit }: { kind: string; softLimit: number | null; hardLimit: number | null }) =>
      (
        await api.PUT('/api/v1/admin/quotas/{workspace}/{kind}', {
          params: { path: { workspace, kind } },
          body: { softLimit, hardLimit },
        })
      ).data,
    [dataLifecycleKeys.adminQuotas(workspace)],
  );
}

/** The workspace's retention periods (FR-ADM-012): what is in effect and whether the workspace sets its own. */
export function useRetention(workspace: string | undefined) {
  return useApiQuery<RetentionSetting[]>(
    dataLifecycleKeys.retention(workspace),
    async () =>
      (
        await api.GET('/api/v1/workspaces/{workspaceId}/retention', {
          params: { path: { workspaceId: workspace ?? '' } },
        })
      ).data ?? [],
    workspace !== undefined,
  );
}

/** Sets the workspace's own period of a category, or null to go back to the platform's. */
export function useSetRetention(workspace: string | undefined) {
  return useApiMutation(
    async ({ category, value }: { category: string; value: number | null }) =>
      (
        await api.PUT('/api/v1/workspaces/{workspaceId}/retention/{category}', {
          params: { path: { workspaceId: workspace ?? '', category } },
          body: { value },
        })
      ).data,
    [dataLifecycleKeys.retention(workspace)],
  );
}

/** The workspace's recent exports (NFR-PRIV-004), newest first. */
export function useExports(workspace: string | undefined) {
  return useApiQuery<WorkspaceExport[]>(
    dataLifecycleKeys.exports(workspace),
    async () =>
      (
        await api.GET('/api/v1/workspaces/{workspaceId}/exports', {
          params: { path: { workspaceId: workspace ?? '' } },
        })
      ).data ?? [],
    workspace !== undefined,
  );
}

/** Starts an export of the workspace. */
export function useStartExport(workspace: string | undefined) {
  return useApiMutation(
    async () =>
      (
        await api.POST('/api/v1/workspaces/{workspaceId}/exports', {
          params: { path: { workspaceId: workspace ?? '' } },
        })
      ).data,
    [dataLifecycleKeys.exports(workspace)],
  );
}
