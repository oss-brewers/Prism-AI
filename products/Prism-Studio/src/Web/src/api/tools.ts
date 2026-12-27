// The Catalogue's tools (T8.2) as the client's screens have them: the generated schema types a number as text or a number, and a missing value
// as null; the screens take numbers and leave a missing value out.
import type { components } from './schema.gen';

type Schemas = components['schemas'];

export type Risk = 'ReadOnly' | 'StateChanging' | 'Destructive';

/** A tool of the catalogue (STU-CAT-3): its risk and whether a call waits for approval under the workspace's policy. */
export interface ToolEntry {
  id: string;
  slug: string;
  name: string;
  description?: string;
  risk: Risk | string;
  source: string;
  enabled: boolean;
  builtin: boolean;
  registrationHash: string;
  /** Whether the policy allows it, and the rules it breaks when not. */
  allowed: boolean;
  policyRules: string[];
  /** Whether a call waits for a person under the policy, and the rule that says so. */
  waitsForApproval: boolean;
  approvalRule?: string;
  inputSchema?: Record<string, unknown>;
  request?: { method: string; url: string; headers?: Record<string, string> };
  credential?: string;
}

/** The outcome of trying a tool: never a secret, and at most 2,000 characters of the answer. */
export interface ToolTest {
  succeeded: boolean;
  status?: number;
  result: string;
  durationMs: number;
}

export function asTool(t: Schemas['ToolView']): ToolEntry {
  return {
    id: t.id, slug: t.slug, name: t.name, risk: t.risk, source: t.source, enabled: t.enabled, builtin: t.builtin, registrationHash: t.registrationHash,
    allowed: t.allowed ?? true, policyRules: t.policyRules ?? [], waitsForApproval: t.waitsForApproval ?? false,
    ...(t.description ? { description: t.description } : {}),
    ...(t.approvalRule ? { approvalRule: t.approvalRule } : {}),
    ...(t.inputSchema && typeof t.inputSchema === 'object' ? { inputSchema: t.inputSchema as Record<string, unknown> } : {}),
    ...(t.request ? { request: { method: t.request.method, url: t.request.url, ...(t.request.headers ? { headers: t.request.headers } : {}) } } : {}),
    ...(t.credential ? { credential: t.credential } : {}),
  };
}

export function asToolTest(t: Schemas['ToolTestView']): ToolTest {
  return {
    succeeded: t.outcome === 'succeeded', result: t.result, durationMs: Number(t.durationMs),
    ...(t.status !== null && t.status !== undefined ? { status: Number(t.status) } : {}),
  };
}
