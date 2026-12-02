import type { components } from '@prismrag/client';

import type { CanvasDocument, ChecklistItem, NodeType } from '@/canvas/document';
import type { DraftSource, VersionSummary } from '@/canvas/draftSource';

import { api, useSessionStore } from './client';
import { useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type Agent = Schemas['AgentDto'];
export type ToolCatalogItem = Schemas['ToolCatalogItem'];
export type McpServer = Schemas['McpServerDto'];
export type McpTool = Schemas['McpToolDto'];

function useWorkspace() {
  return useSessionStore((state) => state.workspace);
}

/** The keys of the agents' server state, by the workspace they act in. */
export const agentKeys = {
  nodes: (workspace: string | undefined, kind: string) => ['catalog', workspace ?? 'personal', 'nodes', kind] as const,
  tools: (workspace: string | undefined) => ['catalog', workspace ?? 'personal', 'tools'] as const,
  mcpServers: (workspace: string | undefined) => ['mcp-servers', workspace ?? 'personal'] as const,
  mcpTools: (workspace: string | undefined, server: string) =>
    ['mcp-servers', workspace ?? 'personal', server, 'tools'] as const,
  agent: (workspace: string | undefined, agent: string) => ['agents', workspace ?? 'personal', agent] as const,
};

/** The node types of a kind of canvas, from the catalogue of the plugins enabled. */
export function useNodeCatalogue(kind: 'agent' | 'pipeline') {
  const workspace = useWorkspace();
  return useApiQuery<NodeType[]>(agentKeys.nodes(workspace, kind), async () => {
    const { data } = await api.GET('/api/v1/catalog/nodes', { params: { query: { kind } } });
    return data ?? [];
  });
}

/** The tools of the catalogue an Agent node can be given (FR-TOOL-001). */
export function useToolCatalogue() {
  const workspace = useWorkspace();
  return useApiQuery<ToolCatalogItem[]>(
    agentKeys.tools(workspace),
    async () => (await api.GET('/api/v1/catalog/tools')).data ?? [],
  );
}

/** The MCP servers the workspace registers. */
export function useMcpServers() {
  const workspace = useWorkspace();
  return useApiQuery<McpServer[]>(
    agentKeys.mcpServers(workspace),
    async () => (await api.GET('/api/v1/mcp-servers')).data ?? [],
  );
}

/** The tools an MCP server lists, read when they are asked for. */
export function useMcpServerTools(server: string, enabled: boolean) {
  const workspace = useWorkspace();
  return useApiQuery<McpTool[]>(
    agentKeys.mcpTools(workspace, server),
    async () =>
      (await api.GET('/api/v1/mcp-servers/{serverId}/tools', { params: { path: { serverId: server } } })).data ?? [],
    enabled,
  );
}

/** An agent. */
export function useAgent(agent: string) {
  const workspace = useWorkspace();
  return useApiQuery<Agent>(agentKeys.agent(workspace, agent), async () => {
    const { data } = await api.GET('/api/v1/agents/{agentId}', { params: { path: { agentId: agent } } });
    if (!data) {
      throw new Error('The agent was not found.');
    }

    return data;
  });
}

function checklistOf(checklist: { readonly items: readonly ChecklistItem[] } | undefined): ChecklistItem[] {
  return [...(checklist?.items ?? [])];
}

function versionOf(version: Schemas['AgentVersionDto']): VersionSummary {
  return {
    number: Number(version.number),
    name: version.name,
    notes: version.notes,
    publishedAt: version.publishedAt,
    publishedBy: version.publishedBy,
    isPublished: version.isPublished,
  };
}

/**
 * An agent's draft as the canvas editor reads and writes it (FR-AGT-004): the draft carries the entity tag of the
 * agent, which a save must send, so that a save over someone else's is refused with 412.
 */
export function agentDraftSource(agent: string): DraftSource {
  const path = { params: { path: { agentId: agent } } };
  return {
    kind: 'agent',
    load: async () => {
      const { data, response } = await api.GET('/api/v1/agents/{agentId}/draft', path);
      return {
        canvas: data?.canvas as CanvasDocument,
        etag: response.headers.get('ETag') ?? undefined,
        checklist: checklistOf(data?.checklist),
      };
    },
    save: async (canvas, etag) => {
      const { data, response } = await api.PUT('/api/v1/agents/{agentId}/draft', {
        ...path,
        headers: { 'If-Match': etag ?? '*' },
        body: { canvas },
      });
      return { etag: response.headers.get('ETag') ?? undefined, checklist: checklistOf(data?.checklist) };
    },
    validate: async () => checklistOf((await api.POST('/api/v1/agents/{agentId}:validate', path)).data),
    versions: async () => ((await api.GET('/api/v1/agents/{agentId}/versions', path)).data ?? []).map(versionOf),
    version: async (number) => {
      const { data } = await api.GET('/api/v1/agents/{agentId}/versions/{number}', {
        params: { path: { agentId: agent, number } },
      });
      return data?.canvas as CanvasDocument;
    },
    publish: async (notes) => {
      const { data } = await api.POST('/api/v1/agents/{agentId}:publish', { ...path, body: { notes: notes ?? null } });
      if (!data) {
        throw new Error('The agent was not published.');
      }

      return versionOf(data);
    },
    restore: async (number) => {
      const { data, response } = await api.POST('/api/v1/agents/{agentId}/versions/{number}:restore', {
        params: { path: { agentId: agent, number } },
      });
      return {
        canvas: data?.canvas as CanvasDocument,
        etag: response.headers.get('ETag') ?? undefined,
        checklist: checklistOf(data?.checklist),
      };
    },
  };
}
