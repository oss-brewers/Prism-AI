import type { components } from '@prismrag/client';

import { api, useSessionStore } from './client';
import { useApiMutation, useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type Memory = Schemas['MemoryDto'];
export type MemoryRequest = Schemas['MemoryRequest'];
export type MemoryMessage = Schemas['MemoryMessageDto'];
export type MemoryItem = Schemas['MemoryItemDto'];
export type MemoryItemSource = Schemas['MemoryItemSourceDto'];

/** The types of memory (FR-MEM-002), raw first; raw is always kept. */
export const memoryTypes = ['raw', 'semantic', 'episodic', 'procedural'] as const;
export type MemoryType = (typeof memoryTypes)[number];

/** The types extracted from the messages. */
export const extractedTypes = ['semantic', 'episodic', 'procedural'] as const;

function useWorkspace() {
  return useSessionStore((state) => state.workspace);
}

/** The keys of the memories' server state, by the workspace they are in. */
export const memoryKeys = {
  all: (workspace: string | undefined) => ['memories', workspace ?? 'personal'] as const,
  one: (workspace: string | undefined, memory: string) => [...memoryKeys.all(workspace), memory] as const,
  messages: (workspace: string | undefined, memory: string) =>
    [...memoryKeys.one(workspace, memory), 'messages'] as const,
  items: (workspace: string | undefined, memory: string, type: string, forgotten: boolean) =>
    [...memoryKeys.one(workspace, memory), 'items', type, forgotten] as const,
};

/** The memories the user can see (FR-MEM-001). */
export function useMemories() {
  const workspace = useWorkspace();
  return useApiQuery<Memory[]>(memoryKeys.all(workspace), async () => {
    const { data } = await api.GET('/api/v1/memories');
    return data ?? [];
  });
}

/** A memory with its settings. */
export function useMemory(memory: string) {
  const workspace = useWorkspace();
  return useApiQuery<Memory>(memoryKeys.one(workspace, memory), async () => {
    const { data } = await api.GET('/api/v1/memories/{memoryId}', { params: { path: { memoryId: memory } } });
    if (!data) throw new Error('The memory was not found.');
    return data;
  });
}

/** A memory's raw messages, the latest first, up to two hundred. */
export function useMemoryMessages(memory: string) {
  const workspace = useWorkspace();
  return useApiQuery<MemoryMessage[]>(memoryKeys.messages(workspace, memory), async () => {
    const { data } = await api.GET('/api/v1/memories/{memoryId}/messages', {
      params: { path: { memoryId: memory }, query: { limit: 200 } },
    });
    return data?.items ?? [];
  });
}

/** A memory's items of a type, or of every type, kept or forgotten, the latest first, up to two hundred (FR-MEM-008). */
export function useMemoryItems(memory: string, type: string, forgotten: boolean) {
  const workspace = useWorkspace();
  return useApiQuery<MemoryItem[]>(memoryKeys.items(workspace, memory, type, forgotten), async () => {
    const { data } = await api.GET('/api/v1/memories/{memoryId}/items', {
      params: { path: { memoryId: memory }, query: { limit: 200, forgotten, ...(type ? { type } : {}) } },
    });
    return data?.items ?? [];
  });
}

/** Creates a memory, or replaces a memory's settings whole. */
export function useSaveMemory() {
  const workspace = useWorkspace();
  return useApiMutation(
    async ({ memory, request }: { memory?: string; request: MemoryRequest }) => {
      const { data } = memory
        ? await api.PUT('/api/v1/memories/{memoryId}', { params: { path: { memoryId: memory } }, body: request })
        : await api.POST('/api/v1/memories', { body: request });
      return data;
    },
    [memoryKeys.all(workspace)],
  );
}

/** Deletes a memory with its messages and items. */
export function useDeleteMemory() {
  const workspace = useWorkspace();
  return useApiMutation(
    async (memory: string) => {
      await api.DELETE('/api/v1/memories/{memoryId}', { params: { path: { memoryId: memory } } });
    },
    [memoryKeys.all(workspace)],
  );
}

/** Searches a memory's items and messages (FR-MEM-007). */
export function useSearchMemory(memory: string) {
  return useApiMutation(async ({ query, types }: { query: string; types?: readonly string[] }) => {
    const { data } = await api.POST('/api/v1/memories/{memoryId}/items/search', {
      params: { path: { memoryId: memory } },
      body: { query, types: types && types.length > 0 ? [...types] : null },
    });
    return data ?? [];
  }, []);
}

/** Edits an item, or forgets it or recalls it again (FR-MEM-008). */
export function useUpdateMemoryItem(memory: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async ({ item, content, forgotten }: { item: string; content?: string; forgotten?: boolean }) => {
      const { data } = await api.PATCH('/api/v1/memories/{memoryId}/items/{itemId}', {
        params: { path: { memoryId: memory, itemId: item } },
        body: { content: content ?? null, forgotten: forgotten ?? null },
      });
      return data;
    },
    [memoryKeys.one(workspace, memory)],
  );
}

/** Deletes an item. */
export function useDeleteMemoryItem(memory: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async (item: string) => {
      await api.DELETE('/api/v1/memories/{memoryId}/items/{itemId}', {
        params: { path: { memoryId: memory, itemId: item } },
      });
    },
    [memoryKeys.one(workspace, memory)],
  );
}

/** The messages an item was extracted from. */
export function useMemoryItemSource(memory: string, item: string | undefined) {
  const workspace = useWorkspace();
  return useApiQuery<MemoryItemSource>(
    [...memoryKeys.one(workspace, memory), 'source', item ?? ''],
    async () => {
      const { data } = await api.GET('/api/v1/memories/{memoryId}/items/{itemId}/source', {
        params: { path: { memoryId: memory, itemId: item ?? '' } },
      });
      if (!data) throw new Error('The item was not found.');
      return data;
    },
    item !== undefined,
  );
}
