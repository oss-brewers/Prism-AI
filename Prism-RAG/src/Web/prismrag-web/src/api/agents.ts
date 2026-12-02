import type { components } from '@prismrag/client';

import type { CanvasDocument, ChecklistItem, NodeType } from '@/canvas/document';
import type { DraftSource, VersionSummary } from '@/canvas/draftSource';

import { api, useSessionStore } from './client';
import { useApiMutation, useApiQuery } from './hooks';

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
        hash: data?.hash,
        checklist: checklistOf(data?.checklist),
      };
    },
    save: async (canvas, etag) => {
      const { data, response } = await api.PUT('/api/v1/agents/{agentId}/draft', {
        ...path,
        headers: { 'If-Match': etag ?? '*' },
        body: { canvas },
      });
      return {
        etag: response.headers.get('ETag') ?? undefined,
        hash: data?.hash,
        checklist: checklistOf(data?.checklist),
      };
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

export type Webhook = Schemas['WebhookDto'];
export type WebhookSecret = Schemas['WebhookSecretDto'];
export type WebhookCall = Schemas['WebhookCallDto'];
export type CreateWebhookRequest = Schemas['CreateWebhookRequest'];
export type AgentTemplate = Schemas['AgentTemplateDto'];
export type PublishSettings = Schemas['PublishSettingsDto'];
export type IssuedEmbedToken = Schemas['IssuedEmbedTokenResponse'];
export type ToolCredential = Schemas['ToolCredentialDto'];
export type McpServerTest = Schemas['McpServerTestDto'];
export type CreateMcpServerRequest = Schemas['CreateMcpServerRequest'];

/** The agents the caller may see, by name and tags (FR-AGT-001). */
export function useAgents(search: string, tag: string | undefined) {
  const workspace = useWorkspace();
  return useApiQuery<Agent[]>(['agents', workspace ?? 'personal', 'list', search, tag ?? ''], async () => {
    const { data } = await api.GET('/api/v1/agents', {
      params: { query: { limit: 200, ...(search ? { search } : {}), ...(tag ? { tag: [tag] } : {}) } },
    });
    return data?.items ?? [];
  });
}

/** The templates an agent can start from (FR-AGT-002). */
export function useAgentTemplates() {
  const workspace = useWorkspace();
  return useApiQuery<AgentTemplate[]>(
    ['agents', workspace ?? 'personal', 'templates'],
    async () => (await api.GET('/api/v1/agents/templates')).data ?? [],
  );
}

/** Creates an agent, blank or from a template. */
export function useCreateAgent() {
  const workspace = useWorkspace();
  return useApiMutation(
    async (request: { name: string; template?: string }) => {
      const { data } = await api.POST('/api/v1/agents', {
        body: { name: request.name, ...(request.template ? { template: request.template } : {}) },
      });
      if (!data) {
        throw new Error('The agent was not created.');
      }

      return data;
    },
    [['agents', workspace ?? 'personal', 'list']],
  );
}

/** An agent's webhooks (FR-AGT-050). */
export function useWebhooks(agent: string) {
  const workspace = useWorkspace();
  return useApiQuery<Webhook[]>(['agents', workspace ?? 'personal', agent, 'webhooks'], async () => {
    const { data } = await api.GET('/api/v1/agents/{agentId}/webhooks', { params: { path: { agentId: agent } } });
    return data ?? [];
  });
}

/** The latest calls of a webhook, the newest first. */
export function useWebhookCalls(agent: string, webhook: string | undefined) {
  const workspace = useWorkspace();
  return useApiQuery<WebhookCall[]>(
    ['agents', workspace ?? 'personal', agent, 'webhooks', webhook ?? '', 'calls'],
    async () => {
      const { data } = await api.GET('/api/v1/agents/{agentId}/webhooks/{webhookId}/calls', {
        params: { path: { agentId: agent, webhookId: webhook ?? '' }, query: { limit: 50 } },
      });
      return data ?? [];
    },
    webhook !== undefined,
  );
}

/** The changes of an agent's webhooks; each answers what the server gave back, a secret shown once included. */
export const webhookCommands = {
  create: async (agent: string, request: CreateWebhookRequest): Promise<WebhookSecret> => {
    const { data } = await api.POST('/api/v1/agents/{agentId}/webhooks', {
      params: { path: { agentId: agent } },
      body: request,
    });
    if (!data) {
      throw new Error('The webhook was not created.');
    }

    return data;
  },
  rotate: async (agent: string, webhook: string): Promise<WebhookSecret> => {
    const { data } = await api.POST('/api/v1/agents/{agentId}/webhooks/{webhookId}:rotate', {
      params: { path: { agentId: agent, webhookId: webhook } },
    });
    if (!data) {
      throw new Error('The webhook was not rotated.');
    }

    return data;
  },
  revoke: async (agent: string, webhook: string): Promise<void> => {
    await api.DELETE('/api/v1/agents/{agentId}/webhooks/{webhookId}', {
      params: { path: { agentId: agent, webhookId: webhook } },
    });
  },
};

/** Whether an agent's public page, widget and embed tokens are open (FR-AGT-053). */
export function usePublishing(agent: string) {
  const workspace = useWorkspace();
  return useApiQuery<PublishSettings>(['agents', workspace ?? 'personal', agent, 'publishing'], async () => {
    const { data } = await api.GET('/api/v1/agents/{agentId}/publishing', { params: { path: { agentId: agent } } });
    return data ?? { public: false, exposeInputs: false };
  });
}

/** The changes of an agent's publishing: its settings, and the embed tokens issued for it. */
export const publishingCommands = {
  set: async (agent: string, settings: PublishSettings): Promise<PublishSettings> => {
    const { data } = await api.PUT('/api/v1/agents/{agentId}/publishing', {
      params: { path: { agentId: agent } },
      body: settings,
    });
    return data ?? settings;
  },
  issue: async (agent: string, allowedOrigins: string[], expiresAt: string): Promise<IssuedEmbedToken> => {
    const { data } = await api.POST('/api/v1/agents/{agentId}/embed-tokens', {
      params: { path: { agentId: agent } },
      body: { allowedOrigins, expiresAt },
    });
    if (!data) {
      throw new Error('The token was not issued.');
    }

    return data;
  },
  revoke: async (agent: string, token: string): Promise<void> => {
    await api.DELETE('/api/v1/agents/{agentId}/embed-tokens/{tokenId}', {
      params: { path: { agentId: agent, tokenId: token } },
    });
  },
};

/** The workspace's tool credentials, without their values (FR-TOOL-004). */
export function useToolCredentials() {
  const workspace = useWorkspace();
  return useApiQuery<ToolCredential[]>(
    ['tool-credentials', workspace ?? 'personal'],
    async () => (await api.GET('/api/v1/tool-credentials')).data ?? [],
  );
}

/** The changes of tool credentials: a value is written and never read back. */
export const credentialCommands = {
  create: async (request: { name: string; kind: string; value: string }) =>
    (await api.POST('/api/v1/tool-credentials', { body: request })).data,
  update: async (id: string, request: { name?: string; value?: string }) =>
    (
      await api.PATCH('/api/v1/tool-credentials/{credentialId}', {
        params: { path: { credentialId: id } },
        body: request,
      })
    ).data,
  remove: async (id: string) => {
    await api.DELETE('/api/v1/tool-credentials/{credentialId}', { params: { path: { credentialId: id } } });
  },
};

/** The changes of MCP servers (FR-TOOL-010): register, test, remove. */
export const mcpCommands = {
  create: async (request: CreateMcpServerRequest) => (await api.POST('/api/v1/mcp-servers', { body: request })).data,
  test: async (id: string): Promise<McpServerTest> => {
    const { data } = await api.POST('/api/v1/mcp-servers/{serverId}:test', { params: { path: { serverId: id } } });
    return data ?? { succeeded: false, tools: [], error: null };
  },
  remove: async (id: string) => {
    await api.DELETE('/api/v1/mcp-servers/{serverId}', { params: { path: { serverId: id } } });
  },
};
