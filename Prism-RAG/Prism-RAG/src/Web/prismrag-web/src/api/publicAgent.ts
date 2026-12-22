import { createPrismRagClient, streamEvents, type components, type ServerEvent } from '@prismrag/client';

import type { RunEvent } from './agentRuns';

export type PublicAgent = components['schemas']['PublicAgentDto'];

function headersOf(token: string): Headers {
  return new Headers({ Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' });
}

/** The published agent an embed token opens (FR-AGT-053). */
export async function readPublicAgent(agent: string, token: string): Promise<PublicAgent> {
  // The embed token is the credential, sent as a bearer token as a key is.
  const client = createPrismRagClient({ baseUrl: globalThis.location.origin, apiKey: token });
  const { data } = await client.GET('/api/v1/public/agents/{agentId}', { params: { path: { agentId: agent } } });
  if (!data) {
    throw new Error('The agent was not found.');
  }

  return data;
}

/** What a visitor sends: a message or the form's values, to start a run, or a reply to the question a run asks. */
export type PublicRunRequest =
  | {
      readonly kind: 'start';
      readonly query?: string;
      readonly inputs?: Record<string, unknown>;
      readonly session?: string;
    }
  | { readonly kind: 'respond'; readonly run: string; readonly requestId: string; readonly payload: unknown };

/** Starts a run of the public agent, or answers the question it asked, and follows its events. */
export async function* streamPublicRun(
  agent: string,
  token: string,
  request: PublicRunRequest,
  signal: AbortSignal,
): AsyncGenerator<ServerEvent<RunEvent>> {
  const base = `${globalThis.location.origin}/api/v1/public/agents/${encodeURIComponent(agent)}/runs`;
  const post =
    request.kind === 'start'
      ? new Request(base, {
          method: 'POST',
          headers: headersOf(token),
          body: JSON.stringify({
            stream: true,
            ...(request.query ? { query: request.query } : {}),
            ...(request.inputs ? { inputs: request.inputs } : {}),
            ...(request.session ? { session: request.session } : {}),
          }),
        })
      : new Request(`${base}/${encodeURIComponent(request.run)}/responses`, {
          method: 'POST',
          headers: headersOf(token),
          body: JSON.stringify({ requestId: request.requestId, payload: request.payload }),
        });
  yield* streamEvents<RunEvent>(post, { signal, retries: 0 });
}
