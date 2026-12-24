import { streamEvents, type components } from '@prismrag/client';

import { api, refreshAntiforgery, useSessionStore } from './client';
import { useApiMutation, useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type ModelProvider = Schemas['ModelProviderResponse'];
export type ProviderInstance = Schemas['ProviderInstanceResponse'];
export type InstanceModel = Schemas['InstanceModelResponse'];
export type UsableModel = Schemas['UsableModelResponse'];
export type DefaultModel = Schemas['DefaultModelResponse'];
export type ConnectionCheck = Schemas['ConnectionCheckResponse'];
export type ProviderHealth = Schemas['ProviderHealthResponse'];
export type PlaygroundChatRequest = Schemas['PlaygroundChatRequest'];
export type PlaygroundChatEvent = Schemas['PlaygroundChatEvent'];
export type PlaygroundUsage = Schemas['PlaygroundUsage'];
export type PlaygroundEmbedRequest = Schemas['PlaygroundEmbedRequest'];
export type PlaygroundEmbedResponse = Schemas['PlaygroundEmbedResponse'];
export type PlaygroundRerankRequest = Schemas['PlaygroundRerankRequest'];
export type PlaygroundRerankResponse = Schemas['PlaygroundRerankResponse'];
export type AccountBalance = Schemas['AccountBalanceResponse'];
export type SpeechSynthesisRequest = Schemas['SpeechSynthesisRequest'];
export type Transcription = Schemas['TranscriptionResponse'];
export type CreateInstanceRequest = Schemas['CreateProviderInstanceRequest'];
export type UpdateInstanceRequest = Schemas['UpdateProviderInstanceRequest'];
export type AddManualModelRequest = Schemas['AddManualModelRequest'];

/** The keys of the model pages' server state, by the workspace they act in. */
export const modelKeys = {
  providers: ['model-providers'] as const,
  instances: (workspace: string | undefined) => ['provider-instances', workspace ?? 'personal'] as const,
  instanceModels: (workspace: string | undefined, instance: string) =>
    ['provider-instances', workspace ?? 'personal', instance, 'models'] as const,
  balance: (workspace: string | undefined, instance: string) =>
    ['provider-instances', workspace ?? 'personal', instance, 'balance'] as const,
  defaults: (workspace: string | undefined) => ['default-models', workspace ?? 'personal'] as const,
  usable: (workspace: string | undefined) => ['models', workspace ?? 'personal'] as const,
  health: ['system', 'providers'] as const,
};

function useWorkspace() {
  return useSessionStore((state) => state.workspace);
}

/** The providers this deployment can connect to (FR-MOD-001). */
export function useModelProviders() {
  return useApiQuery<ModelProvider[]>(
    modelKeys.providers,
    async () => (await api.GET('/api/v1/model-providers')).data ?? [],
  );
}

/** The workspace's provider instances (FR-MOD-003). */
export function useProviderInstances() {
  const workspace = useWorkspace();
  return useApiQuery<ProviderInstance[]>(
    modelKeys.instances(workspace),
    async () => (await api.GET('/api/v1/provider-instances')).data ?? [],
  );
}

export function useCreateInstance() {
  const workspace = useWorkspace();
  return useApiMutation(
    async (request: CreateInstanceRequest) => (await api.POST('/api/v1/provider-instances', { body: request })).data,
    [modelKeys.instances(workspace), modelKeys.usable(workspace)],
  );
}

export function useUpdateInstance() {
  const workspace = useWorkspace();
  return useApiMutation(
    async ({ id, change }: { id: string; change: UpdateInstanceRequest }) =>
      (
        await api.PATCH('/api/v1/provider-instances/{instanceId}', {
          params: { path: { instanceId: id } },
          body: change,
        })
      ).data,
    [modelKeys.instances(workspace), modelKeys.usable(workspace), modelKeys.defaults(workspace)],
  );
}

export function useDeleteInstance() {
  const workspace = useWorkspace();
  return useApiMutation(
    async (id: string) => {
      await api.DELETE('/api/v1/provider-instances/{instanceId}', { params: { path: { instanceId: id } } });
    },
    [modelKeys.instances(workspace), modelKeys.usable(workspace), modelKeys.defaults(workspace)],
  );
}

/** Checks a saved instance's connection (FR-MOD-004). */
export function useCheckInstance() {
  return useApiMutation(
    async (id: string) =>
      (await api.POST('/api/v1/provider-instances/{instanceId}/check', { params: { path: { instanceId: id } } })).data,
  );
}

/** An instance's models: discovered, preset or added by hand (FR-MOD-005…007). */
export function useInstanceModels(instance: string, enabled = true) {
  const workspace = useWorkspace();
  return useApiQuery<InstanceModel[]>(
    modelKeys.instanceModels(workspace, instance),
    async () =>
      (await api.GET('/api/v1/provider-instances/{instanceId}/models', { params: { path: { instanceId: instance } } }))
        .data ?? [],
    enabled,
  );
}

export function useSetModelEnabled(instance: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async ({ name, enabled }: { name: string; enabled: boolean }) =>
      (
        await api.PATCH('/api/v1/provider-instances/{instanceId}/models/{model}', {
          params: { path: { instanceId: instance, model: name } },
          body: { enabled },
        })
      ).data,
    [modelKeys.instanceModels(workspace, instance), modelKeys.usable(workspace)],
  );
}

export function useAddManualModel(instance: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async (request: AddManualModelRequest) =>
      (
        await api.POST('/api/v1/provider-instances/{instanceId}/models', {
          params: { path: { instanceId: instance } },
          body: request,
        })
      ).data,
    [modelKeys.instanceModels(workspace, instance), modelKeys.usable(workspace)],
  );
}

export function useRemoveManualModel(instance: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async (name: string) => {
      await api.DELETE('/api/v1/provider-instances/{instanceId}/models/{model}', {
        params: { path: { instanceId: instance, model: name } },
      });
    },
    [modelKeys.instanceModels(workspace, instance), modelKeys.usable(workspace)],
  );
}

/** The default model of each capability (FR-MOD-008, 009). */
export function useDefaultModels() {
  const workspace = useWorkspace();
  return useApiQuery<DefaultModel[]>(
    modelKeys.defaults(workspace),
    async () => (await api.GET('/api/v1/default-models')).data ?? [],
  );
}

export function useSetDefaultModel() {
  const workspace = useWorkspace();
  return useApiMutation(
    async ({ capability, model }: { capability: string; model: string }) =>
      (
        await api.PUT('/api/v1/default-models/{capability}', {
          params: { path: { capability } },
          body: { model },
        })
      ).data,
    [modelKeys.defaults(workspace)],
  );
}

export function useResetDefaultModel() {
  const workspace = useWorkspace();
  return useApiMutation(
    async (capability: string) => {
      await api.DELETE('/api/v1/default-models/{capability}', { params: { path: { capability } } });
    },
    [modelKeys.defaults(workspace)],
  );
}

/** Every enabled model of the workspace, for the selectors, which filter them by capability. */
export function useUsableModels() {
  const workspace = useWorkspace();
  return useApiQuery<UsableModel[]>(
    modelKeys.usable(workspace),
    async () => (await api.GET('/api/v1/models')).data ?? [],
  );
}

/** The circuits of the provider instances, for platform administrators. */
export function useProviderHealth() {
  return useApiQuery<ProviderHealth[]>(
    modelKeys.health,
    async () => (await api.GET('/api/v1/system/providers')).data ?? [],
  );
}

/** What is left on an instance's account, where its provider says (FR-MOD-015). */
export function useInstanceBalance(instance: string) {
  const workspace = useWorkspace();
  return useApiQuery<AccountBalance | undefined>(
    modelKeys.balance(workspace, instance),
    async () =>
      (await api.GET('/api/v1/provider-instances/{instanceId}/balance', { params: { path: { instanceId: instance } } }))
        .data,
  );
}

/** A test rerank (FR-MOD-018). */
export function usePlaygroundRerank() {
  return useApiMutation(
    async (request: PlaygroundRerankRequest) => (await api.POST('/api/v1/models/rerank', { body: request })).data,
  );
}

/** A test transcription of a recording by the model named (FR-MOD-018). */
export async function playgroundTranscribe(model: string, recording: Blob): Promise<Transcription> {
  const { data } = await api.POST('/api/v1/speech/transcriptions', {
    params: { query: { model } },
    // The recording is the body as it is.
    body: recording as unknown as never,
    bodySerializer: (body: unknown) => body as Blob,
    headers: { 'Content-Type': recording.type || 'application/octet-stream' },
  });
  if (!data) {
    throw new Error('The recording could not be transcribed.');
  }

  return data;
}

/** A test text read aloud by the model named (FR-MOD-018). */
export async function playgroundSynthesize(request: SpeechSynthesisRequest): Promise<Blob> {
  const { data } = await api.POST('/api/v1/speech/synthesis', { body: request, parseAs: 'blob' });
  if (!data) {
    throw new Error('The text could not be read aloud.');
  }

  return data;
}

/** A test embedding (FR-MOD-018). */
export function usePlaygroundEmbed() {
  return useApiMutation(
    async (request: PlaygroundEmbedRequest) => (await api.POST('/api/v1/models/embed', { body: request })).data,
  );
}

/**
 * Sends a test prompt and yields the events of its answer as they arrive (FR-MOD-018). The request carries the
 * workspace and the anti-forgery token as every change does; a refusal before the answer begins is thrown as an
 * `ApiError`. The answer is not resumed when its connection drops.
 */
export async function* streamPlaygroundChat(
  request: PlaygroundChatRequest,
  signal?: AbortSignal,
): AsyncGenerator<{ readonly event: string; readonly data: PlaygroundChatEvent }> {
  const { workspace, antiforgery } = useSessionStore.getState();
  const token = antiforgery ?? (await refreshAntiforgery());
  const headers = new Headers({ 'Content-Type': 'application/json' });
  if (workspace) {
    headers.set('X-Workspace-Id', workspace);
  }

  if (token) {
    headers.set('X-CSRF-TOKEN', token);
  }

  const post = new Request(`${globalThis.location.origin}/api/v1/models/chat`, {
    method: 'POST',
    headers,
    body: JSON.stringify(request),
    credentials: 'include',
  });
  for await (const item of streamEvents<PlaygroundChatEvent>(post, { retries: 0, ...(signal ? { signal } : {}) })) {
    yield { event: item.event, data: item.data };
  }
}
