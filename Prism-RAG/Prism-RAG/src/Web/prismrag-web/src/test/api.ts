import type { components } from '@prismrag/client';
import { http, HttpResponse, type JsonBodyType } from 'msw';

import { server } from './server';

type Schemas = components['schemas'];

/** The address the web client calls in tests: the page's own origin. */
export { HttpResponse } from 'msw';

export const origin = globalThis.location.origin;

/** A user as `/api/v1/me` returns it. */
export function profile(change: Partial<Schemas['ProfileResponse']> = {}): Schemas['ProfileResponse'] {
  return {
    id: 'usr_01',
    email: 'priya@example.com',
    displayName: 'Priya',
    emailConfirmed: true,
    isPlatformAdmin: false,
    locale: 'en-GB',
    timeZone: 'Europe/London',
    theme: 'system',
    ...change,
  };
}

/** A workspace as `/api/v1/workspaces` lists it. */
export function workspace(change: Partial<Schemas['WorkspaceResponse']> = {}): Schemas['WorkspaceResponse'] {
  return {
    id: 'ws_personal',
    name: 'Personal',
    isPersonal: true,
    role: 'owner',
    ownerUserId: 'usr_01',
    createdAt: '2026-11-26T09:00:00Z',
    requireMfa: false,
    ...change,
  };
}

/** An invitation as `/api/v1/workspaces/{id}/invitations` lists it. */
export function invitation(change: Partial<Schemas['InvitationResponse']> = {}): Schemas['InvitationResponse'] {
  return {
    id: 'i1',
    email: 'eve@example.com',
    role: 'viewer',
    status: 'pending',
    invitedBy: 'usr_01',
    createdAt: '2026-11-26T09:00:00Z',
    expiresAt: '2026-12-03T09:00:00Z',
    link: null,
    ...change,
  };
}

/** A problem document, as the API answers a failure. */
export function problem(status: number, code: string, detail: string, errors?: Record<string, string[]>) {
  return HttpResponse.json(
    { status, title: 'Failed', detail, code, traceId: 'trace-1', ...(errors ? { errors } : {}) },
    { status },
  );
}

/** Answers the anti-forgery token, a signed-in session (or none) and the workspaces, as every page needs. */
export function signedIn(
  user: Schemas['ProfileResponse'] | null = profile(),
  workspaces: Schemas['WorkspaceResponse'][] = [workspace()],
) {
  server.use(
    http.get(`${origin}/api/v1/auth/antiforgery`, () =>
      HttpResponse.json({ token: 'csrf-token', headerName: 'X-CSRF-TOKEN' }),
    ),
    http.get(`${origin}/api/v1/me`, () =>
      user ? HttpResponse.json(user) : problem(401, 'auth.required', 'Sign in first.'),
    ),
    http.get(`${origin}/api/v1/workspaces`, () => HttpResponse.json(workspaces)),
    http.get(`${origin}/api/v1/auth/external`, () => HttpResponse.json([])),
    http.get(`${origin}/api/v1/me/mfa`, () =>
      HttpResponse.json({ hasSecondFactor: false, totpEnabled: false, recoveryCodesLeft: 0, passkeys: [] }),
    ),
  );
}

/** Makes the response of a request. */
export type Responder = (request: Request) => Response | Promise<Response>;

function isResponder(body: JsonBodyType | Responder): body is Responder {
  return typeof body === 'function';
}

/** Answers one route with a body, and records the requests it gets. */
export function answer(
  method: 'get' | 'post' | 'patch' | 'put' | 'delete',
  path: string,
  body: JsonBodyType | Responder,
  status = 200,
) {
  const requests: Request[] = [];
  const respond: Responder = isResponder(body)
    ? body
    : () => (status === 204 ? new HttpResponse(null, { status }) : HttpResponse.json(body, { status }));
  server.use(
    http[method](`${origin}${path}`, ({ request }) => {
      requests.push(request.clone());
      return respond(request);
    }),
  );
  return requests;
}
