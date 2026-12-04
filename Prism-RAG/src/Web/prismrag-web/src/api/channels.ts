import type { components } from '@prismrag/client';

import { api, useSessionStore } from './client';
import { useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type Channel = Schemas['ChannelDto'];
export type ChannelPlugin = Schemas['ChannelPluginDto'];
export type ChannelRequest = Schemas['ChannelRequest'];

function useWorkspace() {
  return useSessionStore((state) => state.workspace);
}

/** The keys of the channels' server state, by the workspace they belong to. */
export const channelKeys = {
  all: (workspace: string | undefined) => ['channels', workspace ?? 'personal'] as const,
  plugins: (workspace: string | undefined) => ['channel-plugins', workspace ?? 'personal'] as const,
  one: (workspace: string | undefined, id: string) => ['channels', workspace ?? 'personal', id] as const,
};

/** The chat platforms the plugins bring (FR-CH-002). */
export function useChannelPlugins() {
  const workspace = useWorkspace();
  return useApiQuery<ChannelPlugin[]>(
    channelKeys.plugins(workspace),
    async () => (await api.GET('/api/v1/channel-plugins')).data ?? [],
  );
}

export function useChannels() {
  const workspace = useWorkspace();
  return useApiQuery<Channel[]>(channelKeys.all(workspace), async () => (await api.GET('/api/v1/channels')).data ?? []);
}

export function useChannel(id: string) {
  const workspace = useWorkspace();
  return useApiQuery<Channel | undefined>(
    channelKeys.one(workspace, id),
    async () => (await api.GET('/api/v1/channels/{channelId}', { params: { path: { channelId: id } } })).data,
  );
}

const channel = (id: string) => ({ params: { path: { channelId: id } } });

export const channelCommands = {
  create: async (request: ChannelRequest) => (await api.POST('/api/v1/channels', { body: request })).data,
  update: async (id: string, request: ChannelRequest) =>
    (await api.PUT('/api/v1/channels/{channelId}', { ...channel(id), body: request })).data,
  remove: async (id: string) => {
    await api.DELETE('/api/v1/channels/{channelId}', channel(id));
  },
  enable: async (id: string, enabled: boolean) =>
    (enabled
      ? await api.POST('/api/v1/channels/{channelId}:enable', channel(id))
      : await api.POST('/api/v1/channels/{channelId}:disable', channel(id))
    ).data,
};
