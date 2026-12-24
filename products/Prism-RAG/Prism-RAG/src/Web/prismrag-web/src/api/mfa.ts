import type { components } from '@prismrag/client';
import { useQueryClient } from '@tanstack/react-query';

import { assertPasskey, createPasskey } from '@/lib/webauthn';

import { api, refreshAntiforgery } from './client';
import { queryKeys, useApiMutation, useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type MfaStatus = Schemas['MfaStatusResponse'];
export type Passkey = Schemas['PasskeyResponse'];
export type TotpEnrolment = Schemas['TotpEnrolmentResponse'];
export type MfaEnrolment = Schemas['MfaEnrolmentResponse'];
export type ScimToken = Schemas['ScimTokenResponse'];
export type CreatedScimToken = Schemas['CreatedScimTokenResponse'];
export type ProvisionedGroup = Schemas['GroupResponse'];
export type GroupRole = Schemas['GroupRoleRequest'];

/** The second-factor methods, by their wire names. */
export type SecondFactorMethod = 'totp' | 'recovery_code' | 'passkey';

export const mfaKeys = {
  status: ['mfa'] as const,
  methods: ['mfa', 'second-factor'] as const,
  scimTokens: ['admin', 'scim-tokens'] as const,
  groups: ['admin', 'groups'] as const,
};

/** The signed-in user's second factors (FR-ID-005). */
export function useMfaStatus(enabled = true) {
  return useApiQuery<MfaStatus | undefined>(
    mfaKeys.status,
    async () => (await api.GET('/api/v1/me/mfa')).data,
    enabled,
  );
}

/** Starts setting up an authenticator app: its secret and the URI a QR code would carry. */
export function useBeginTotp() {
  return useApiMutation(async () => (await api.POST('/api/v1/me/mfa/totp')).data);
}

/**
 * Confirms the authenticator app with a code of it. The session now records the second factor, and the anti-forgery
 * token is fetched again for it.
 */
export function useConfirmTotp() {
  return useApiMutation(
    async (code: string) => {
      const { data } = await api.POST('/api/v1/me/mfa/totp/confirm', { body: { code } });
      await refreshAntiforgery();
      return data;
    },
    [mfaKeys.status, queryKeys.workspaces],
  );
}

export function useDisableTotp() {
  return useApiMutation(async () => {
    await api.DELETE('/api/v1/me/mfa/totp');
  }, [mfaKeys.status]);
}

export function useRegenerateRecoveryCodes() {
  return useApiMutation(async () => (await api.POST('/api/v1/me/mfa/recovery-codes')).data, [mfaKeys.status]);
}

/** Registers a passkey: the server's options, the browser's credential, and the server's check of it. */
export function useRegisterPasskey() {
  return useApiMutation(
    async (name: string) => {
      const options = (await api.POST('/api/v1/me/mfa/passkeys/options')).data;
      const credential = await createPasskey(options?.options as Record<string, unknown>);
      const { data } = await api.POST('/api/v1/me/mfa/passkeys', {
        body: { credential, name: name.length > 0 ? name : null },
      });
      await refreshAntiforgery();
      return data;
    },
    [mfaKeys.status, queryKeys.workspaces],
  );
}

export function useRemovePasskey() {
  return useApiMutation(
    async (passkeyId: string) => {
      await api.DELETE('/api/v1/me/mfa/passkeys/{passkeyId}', { params: { path: { passkeyId } } });
    },
    [mfaKeys.status],
  );
}

/** The second factors a sign-in waiting for one can be finished with. */
export function useSecondFactorMethods(enabled: boolean) {
  return useApiQuery<readonly string[]>(
    mfaKeys.methods,
    async () => (await api.GET('/api/v1/auth/second-factor')).data?.methods ?? [],
    enabled,
  );
}

/** Finishes a sign-in with a code: the authenticator app's or a recovery code. */
export function useVerifySecondFactor() {
  const queryClient = useQueryClient();
  return useApiMutation(async (request: { readonly method: SecondFactorMethod; readonly code: string }) => {
    await api.POST('/api/v1/auth/second-factor', { body: { method: request.method, code: request.code } });
    await refreshAntiforgery();
    await queryClient.invalidateQueries();
  });
}

/** Finishes a sign-in with a passkey. */
export function usePasskeySecondFactor() {
  const queryClient = useQueryClient();
  return useApiMutation(async () => {
    const options = (await api.POST('/api/v1/auth/second-factor/passkey/options')).data;
    const credential = await assertPasskey(options?.options as Record<string, unknown>);
    await api.POST('/api/v1/auth/second-factor/passkey', { body: { credential } });
    await refreshAntiforgery();
    await queryClient.invalidateQueries();
  });
}

/** Requires a second factor of a workspace's members, or no longer; the owner only. */
export function useSetWorkspaceMfaPolicy(workspace: string) {
  return useApiMutation(
    async (requireMfa: boolean) =>
      (
        await api.PUT('/api/v1/workspaces/{workspaceId}/mfa-policy', {
          params: { path: { workspaceId: workspace } },
          body: { requireMfa },
        })
      ).data,
    [queryKeys.workspaces],
  );
}

/** The identity providers' provisioning tokens (FR-ID-007), for platform administrators. */
export function useScimTokens() {
  return useApiQuery<readonly ScimToken[]>(
    mfaKeys.scimTokens,
    async () => (await api.GET('/api/v1/admin/scim/tokens')).data ?? [],
  );
}

export function useCreateScimToken() {
  return useApiMutation(
    async (request: { readonly name: string }) =>
      (await api.POST('/api/v1/admin/scim/tokens', { body: { name: request.name } })).data,
    [mfaKeys.scimTokens],
  );
}

export function useRevokeScimToken() {
  return useApiMutation(
    async (tokenId: string) => {
      await api.DELETE('/api/v1/admin/scim/tokens/{tokenId}', { params: { path: { tokenId } } });
    },
    [mfaKeys.scimTokens],
  );
}

/** The groups the identity providers provisioned, with the workspace roles each grants. */
export function useProvisionedGroups() {
  return useApiQuery<readonly ProvisionedGroup[]>(
    mfaKeys.groups,
    async () => (await api.GET('/api/v1/admin/groups')).data ?? [],
  );
}

export function useSetGroupRoles() {
  return useApiMutation(
    async (request: { readonly groupId: string; readonly roles: readonly GroupRole[] }) =>
      (
        await api.PUT('/api/v1/admin/groups/{groupId}/roles', {
          params: { path: { groupId: request.groupId } },
          body: { roles: [...request.roles] },
        })
      ).data,
    [mfaKeys.groups, ['admin', 'workspaces']],
  );
}
