// The Catalogue's MCP servers (T8.3) as the client's screens have them: the generated schema types a risk as text and a missing value as null;
// the screens take the three risks and leave a missing value out.
import type { components } from './schema.gen';
import type { Risk } from './tools';

type Schemas = components['schemas'];

/** An MCP server of the catalogue (STU-CAT-4): its accepted tools with their risks, and what its last list differs by until accepted. */
export interface McpServer {
  id: string;
  slug: string;
  name: string;
  url: string;
  enabled: boolean;
  tools: { name: string; risk: Risk }[];
  /** The hash of the list last read, which an acceptance names. */
  toolsHash?: string;
  /** After a refresh, the tools that differ from the accepted ones, until accepted. */
  pending?: { added: { name: string; risk: Risk }[]; removed: string[]; changed: { name: string; risk: Risk }[] };
  refreshError?: string;
}

const risk = (r: string): Risk => (r === 'ReadOnly' || r === 'StateChanging' ? r : 'Destructive');

export function asMcpServer(s: Schemas['McpServerView']): McpServer {
  return {
    id: s.id, slug: s.slug, name: s.name, url: s.url, enabled: s.enabled,
    tools: (s.tools ?? []).map((t) => ({ name: t.name, risk: risk(t.risk) })),
    ...(s.toolsHash ? { toolsHash: s.toolsHash } : {}),
    ...(s.pending ? { pending: {
      added: s.pending.added.map((t) => ({ name: t.name, risk: risk(t.risk) })),
      removed: [...s.pending.removed],
      changed: s.pending.changed.map((t) => ({ name: t.name, risk: risk(t.risk) })),
    } } : {}),
    ...(s.refreshError ? { refreshError: s.refreshError } : {}),
  };
}
