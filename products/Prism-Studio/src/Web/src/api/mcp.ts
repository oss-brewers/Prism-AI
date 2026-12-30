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
  /** The accepted tools, each with whether the registration offers it to agents. */
  tools: { name: string; risk: Risk; description?: string; offered: boolean }[];
  /** The hash of the list last read, which an acceptance names. */
  toolsHash?: string;
  /** After a refresh, the tools that differ from the accepted ones, until accepted. */
  pending?: { added: { name: string; risk: Risk }[]; removed: string[]; changed: { name: string; risk: Risk }[] };
  refreshError?: string;
  /** The risk of a tool the registration does not classify. */
  defaultRisk: Risk;
  /** The headers its requests carry, each by the name of the secret or tool credential that holds its value; never a value. */
  headers: Record<string, string>;
  /** Risks by tool, where they differ from the default. */
  toolRisks: Record<string, Risk>;
  /** The tools offered, by the server's names; every accepted tool when absent. */
  allowedTools?: string[];
  /** Whether the workspace's policy allows its host, and the rules it breaks when not. */
  allowed: boolean;
  policyRules: string[];
  refreshedAt?: string;
  acceptedAt?: string;
  acceptedBy?: string;
}

/** The body of `POST /mcp-servers` and `PUT /mcp-servers/{server}`; a PUT replaces the registration, so a header left out is dropped. */
export type McpServerBody = Schemas['McpServerBody'];

const risk = (r: string): Risk => (r === 'ReadOnly' || r === 'StateChanging' ? r : 'Destructive');

export function asMcpServer(s: Schemas['McpServerView']): McpServer {
  return {
    id: s.id, slug: s.slug, name: s.name, url: s.url, enabled: s.enabled,
    tools: (s.tools ?? []).map((t) => ({ name: t.name, risk: risk(t.risk), offered: t.offered ?? true, ...(t.description ? { description: t.description } : {}) })),
    ...(s.toolsHash ? { toolsHash: s.toolsHash } : {}),
    ...(s.pending ? { pending: {
      added: s.pending.added.map((t) => ({ name: t.name, risk: risk(t.risk) })),
      removed: [...s.pending.removed],
      changed: s.pending.changed.map((t) => ({ name: t.name, risk: risk(t.risk) })),
    } } : {}),
    ...(s.refreshError ? { refreshError: s.refreshError } : {}),
    defaultRisk: risk((s.defaultRisk as string | undefined) ?? 'StateChanging'), headers: { ...(s.headers ?? {}) },
    toolRisks: Object.fromEntries(Object.entries(s.toolRisks ?? {}).map(([name, r]) => [name, risk(r)])),
    ...(s.allowedTools ? { allowedTools: [...s.allowedTools] } : {}),
    allowed: s.allowed ?? true, policyRules: [...(s.policyRules ?? [])],
    ...(s.refreshedAt ? { refreshedAt: s.refreshedAt } : {}),
    ...(s.acceptedAt ? { acceptedAt: s.acceptedAt } : {}),
    ...(s.acceptedBy ? { acceptedBy: s.acceptedBy } : {}),
  };
}
