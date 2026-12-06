import { ApiError, type components } from '@prismrag/client';
import { useMutation, useQuery, useQueryClient, type QueryKey, type UseMutationOptions } from '@tanstack/react-query';

import { api, refreshAntiforgery, useSessionStore } from './client';

type Schemas = components['schemas'];
export type Profile = Schemas['ProfileResponse'];
export type Workspace = Schemas['WorkspaceResponse'];
export type Member = Schemas['MemberResponse'];
export type Invitation = Schemas['InvitationResponse'];
export type ApiKey = Schemas['ApiKeyResponse'];
export type CreatedApiKey = Schemas['CreatedApiKeyResponse'];

/** The keys of the server-state cache, in one place so that a change invalidates exactly what it changed. */
export const queryKeys = {
  session: ['session'] as const,
  workspaces: ['workspaces'] as const,
  members: (workspace: string) => ['workspaces', workspace, 'members'] as const,
  invitations: (workspace: string) => ['workspaces', workspace, 'invitations'] as const,
  apiKeys: (workspace: string | undefined) => ['api-keys', workspace ?? 'personal'] as const,
};

/** The field errors of a failed mutation, by field, for a form; empty for other errors. */
export function fieldErrors(error: unknown): Readonly<Record<string, string>> {
  if (!(error instanceof ApiError)) {
    return {};
  }

  return Object.fromEntries(Object.entries(error.errors).map(([field, messages]) => [field, messages[0] ?? '']));
}

/** The message of an error, for a toast or an error state. */
export function messageOf(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}

/** A query of the API; an error is an `ApiError`. */
export function useApiQuery<T>(key: QueryKey, read: () => Promise<T>, enabled = true) {
  return useQuery<T, ApiError>({ queryKey: key, queryFn: read, enabled });
}

/** A change through the API, which invalidates the keys given once it succeeds. */
export function useApiMutation<TInput, TOutput>(
  change: (input: TInput) => Promise<TOutput>,
  invalidates: readonly QueryKey[] = [],
  options: UseMutationOptions<TOutput, ApiError, TInput> = {},
) {
  const queryClient = useQueryClient();
  return useMutation<TOutput, ApiError, TInput>({
    ...options,
    mutationFn: change,
    onSuccess: async (...args) => {
      await Promise.all(invalidates.map((queryKey) => queryClient.invalidateQueries({ queryKey })));
      await options.onSuccess?.(...args);
    },
  });
}

/** The signed-in user, or null when nobody is signed in. */
export function useSession() {
  return useApiQuery<Profile | null>(queryKeys.session, readSession);
}

export async function readSession(): Promise<Profile | null> {
  try {
    const { data } = await api.GET('/api/v1/me');
    return data ?? null;
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) {
      return null;
    }

    throw error;
  }
}

export function useSignIn() {
  const queryClient = useQueryClient();
  return useApiMutation(
    async (credentials: Schemas['SignInRequest']) => {
      await refreshAntiforgery();
      await api.POST('/api/v1/auth/sign-in', { body: credentials });
      await refreshAntiforgery();
      await queryClient.invalidateQueries();
    },
    [queryKeys.session],
  );
}

export function useSignOut() {
  const queryClient = useQueryClient();
  return useApiMutation(async () => {
    await api.POST('/api/v1/auth/sign-out');
    useSessionStore.getState().setWorkspace(undefined);
    await refreshAntiforgery();
    queryClient.clear();
  });
}

export function useRegister() {
  return useApiMutation(async (request: Schemas['RegisterRequest']) => {
    await refreshAntiforgery();
    await api.POST('/api/v1/auth/register', { body: request });
  });
}

export function useBootstrap() {
  return useApiMutation(async (request: Schemas['BootstrapRequest']) => {
    await refreshAntiforgery();
    await api.POST('/api/v1/auth/bootstrap', { body: request });
  });
}

export function useRequestPasswordReset() {
  return useApiMutation(async (request: Schemas['PasswordResetRequestRequest']) => {
    await refreshAntiforgery();
    await api.POST('/api/v1/auth/password/reset-request', { body: request });
  });
}

/** The external identity providers the sign-in page offers (FR-ID-003); none when the request fails. */
export function useExternalProviders() {
  return useApiQuery<Schemas['ExternalProviderResponse'][]>(['external-providers'], async () => {
    try {
      const { data } = await api.GET('/api/v1/auth/external');
      return data ?? [];
    } catch {
      return [];
    }
  });
}

/** The address of the start of a sign-in through a provider, which the browser goes to, with where to come back. */
export function externalSignInUrl(provider: string, returnTo: string | null): string {
  const start = `/api/v1/auth/external/${encodeURIComponent(provider)}/start`;
  return returnTo ? `${start}?returnUrl=${encodeURIComponent(returnTo)}` : start;
}

export function useConfirmEmail() {
  return useApiMutation(async (token: string) => {
    await refreshAntiforgery();
    await api.POST('/api/v1/auth/email/confirm', { body: { token } });
  });
}

export function useResendConfirmation() {
  return useApiMutation(async (email: string) => {
    await refreshAntiforgery();
    await api.POST('/api/v1/auth/email/resend', { body: { email } });
  });
}

/** Deletes the signed-in user's account (FR-ID-042); the session ends with it. */
export function useDeleteAccount() {
  const queryClient = useQueryClient();
  return useApiMutation(async (request: Schemas['DeleteAccountRequest']) => {
    await api.DELETE('/api/v1/me', { body: request });
    useSessionStore.getState().setWorkspace(undefined);
    await refreshAntiforgery();
    queryClient.clear();
  });
}

export function useResetPassword() {
  return useApiMutation(async (request: Schemas['PasswordResetRequest']) => {
    await refreshAntiforgery();
    await api.POST('/api/v1/auth/password/reset', { body: request });
  });
}

export function useUpdateProfile() {
  return useApiMutation(
    async (change: Schemas['UpdateProfileRequest']) => (await api.PATCH('/api/v1/me', { body: change })).data,
    [queryKeys.session],
  );
}

export function useWorkspaces(enabled = true) {
  return useApiQuery<Workspace[]>(
    queryKeys.workspaces,
    async () => (await api.GET('/api/v1/workspaces')).data ?? [],
    enabled,
  );
}

export function useCreateWorkspace() {
  return useApiMutation(
    async (request: Schemas['CreateWorkspaceRequest']) =>
      (await api.POST('/api/v1/workspaces', { body: request })).data,
    [queryKeys.workspaces],
  );
}

export function useMembers(workspace: string) {
  return useApiQuery<Member[]>(
    queryKeys.members(workspace),
    async () =>
      (await api.GET('/api/v1/workspaces/{workspaceId}/members', { params: { path: { workspaceId: workspace } } }))
        .data ?? [],
  );
}

export function useChangeRole(workspace: string) {
  return useApiMutation(
    async ({ userId, role }: { userId: string; role: string }) => {
      await api.PATCH('/api/v1/workspaces/{workspaceId}/members/{userId}', {
        params: { path: { workspaceId: workspace, userId } },
        body: { role },
      });
    },
    [queryKeys.members(workspace)],
  );
}

export function useRemoveMember(workspace: string) {
  return useApiMutation(
    async (userId: string) => {
      await api.DELETE('/api/v1/workspaces/{workspaceId}/members/{userId}', {
        params: { path: { workspaceId: workspace, userId } },
      });
    },
    [queryKeys.members(workspace)],
  );
}

export function useInvitations(workspace: string, enabled = true) {
  return useApiQuery<Invitation[]>(
    queryKeys.invitations(workspace),
    async () =>
      (await api.GET('/api/v1/workspaces/{workspaceId}/invitations', { params: { path: { workspaceId: workspace } } }))
        .data ?? [],
    enabled,
  );
}

export function useInvite(workspace: string) {
  return useApiMutation(
    async (request: Schemas['InviteMemberRequest']) =>
      (
        await api.POST('/api/v1/workspaces/{workspaceId}/invitations', {
          params: { path: { workspaceId: workspace } },
          body: request,
        })
      ).data,
    [queryKeys.invitations(workspace)],
  );
}

export function useRevokeInvitation(workspace: string) {
  return useApiMutation(
    async (invitationId: string) => {
      await api.DELETE('/api/v1/workspaces/{workspaceId}/invitations/{invitationId}', {
        params: { path: { workspaceId: workspace, invitationId } },
      });
    },
    [queryKeys.invitations(workspace)],
  );
}

export function useAcceptInvitation() {
  return useApiMutation(
    async (token: string) =>
      (await api.POST('/api/v1/invitations/{token}/accept', { params: { path: { token } } })).data,
    [queryKeys.workspaces],
  );
}

export function useApiKeys() {
  const workspace = useSessionStore((state) => state.workspace);
  return useApiQuery<ApiKey[]>(
    queryKeys.apiKeys(workspace),
    async () => (await api.GET('/api/v1/api-keys')).data ?? [],
  );
}

export function useCreateApiKey() {
  const workspace = useSessionStore((state) => state.workspace);
  return useApiMutation(
    async (request: Schemas['CreateApiKeyRequest']) => (await api.POST('/api/v1/api-keys', { body: request })).data,
    [queryKeys.apiKeys(workspace)],
  );
}

export function useRevokeApiKey() {
  const workspace = useSessionStore((state) => state.workspace);
  return useApiMutation(
    async (keyId: string) => {
      await api.DELETE('/api/v1/api-keys/{keyId}', { params: { path: { keyId } } });
    },
    [queryKeys.apiKeys(workspace)],
  );
}
