// A person's data (T11.6; L06, sections 6 and 7.1): an administrator or the owner asks Studio to export or to delete what the workspace holds
// of one person, across Studio's own parts and every component, as an operation. The person is a member (`user:<id>`) or a visitor of a
// shared app, by the identifier the app knows them by. Each part reports how many records it exported or removed; an export's content is in
// the request itself once it has succeeded. Studio lists the workspace's requests, the newest first, each with who asked it and without what
// an export holds; a server from before it listed them answers 404, and only then does the client keep the identifiers of those asked from
// this browser, as it did.
import { readJson, removeKey, writeJson } from '@/lib/storage';
import { ApiError } from './problems';
import type { components } from './schema.gen';

export type PrivacyRequest = components['schemas']['PrivacyRequestView'];
export type PrivacyKind = 'export' | 'delete';

/** The subject of the erasure Studio starts itself when an account is deleted. */
export const systemRequester = 'system:privacy';

/** Whether the list of requests failed because the server has none: one from before Studio listed them. */
export function listsNoRequests(error: unknown): boolean {
  return error instanceof ApiError && error.status === 404;
}

/** What an export says it does not hold: the sentences each part put in its `notIncluded`, in the parts' order. */
export function notIncluded(exported: unknown): string[] {
  if (exported === null || typeof exported !== 'object') return [];
  return Object.values(exported as Record<string, unknown>).flatMap((part) => {
    const sentences = part !== null && typeof part === 'object' ? (part as { notIncluded?: unknown }).notIncluded : undefined;
    return Array.isArray(sentences) ? sentences.filter((s): s is string => typeof s === 'string') : [];
  });
}

/** The user a subject names (`user:<id>`), or undefined for a visitor's identifier. */
export function userOfSubject(subject: string): string | undefined {
  return subject.startsWith('user:') ? subject.slice(5) : undefined;
}

/** A request the browser remembers, for a server that lists none: enough to name it before it is read again. */
export interface KnownRequest {
  id: string;
  kind: PrivacyKind;
  subject: string;
  /** The person's name when they were chosen from the members; a visitor has only their identifier. */
  name?: string;
}

const limit = 20;
const storageKey = (workspace: string) => `prism.studio.privacy.${workspace}`;

/** Drops what this browser remembered of the workspace's requests: the server lists them now. */
export function forgetKnownRequests(workspace: string): void {
  removeKey('local', storageKey(workspace));
}

/** The requests asked from this browser in the workspace, newest first. Identifiers only: never what a request holds. */
export function knownRequests(workspace: string): KnownRequest[] {
  const stored = readJson<KnownRequest[]>('local', storageKey(workspace));
  return Array.isArray(stored) ? stored.filter((r) => typeof r?.id === 'string' && typeof r.subject === 'string') : [];
}

export function rememberRequest(workspace: string, request: KnownRequest): KnownRequest[] {
  const next = [request, ...knownRequests(workspace).filter((r) => r.id !== request.id)].slice(0, limit);
  writeJson('local', storageKey(workspace), next);
  return next;
}

export function forgetRequest(workspace: string, id: string): KnownRequest[] {
  const next = knownRequests(workspace).filter((r) => r.id !== id);
  writeJson('local', storageKey(workspace), next);
  return next;
}

/** Whether a request has ended, well or badly. A failed one is taken up again by Studio, five times in all, so it is still followed. */
export function hasEnded(request: Pick<PrivacyRequest, 'state'> | undefined): boolean {
  return request?.state === 'succeeded';
}

/** The subject of a member, as the server names a person. */
export function subjectOfMember(userId: string): string {
  return `user:${userId}`;
}

/** A visitor's identifier as the server takes it: 1 to 200 characters without white space. */
export function subjectProblem(subject: string): 'empty' | 'space' | 'long' | undefined {
  if (subject === '') return 'empty';
  if (/\s/.test(subject)) return 'space';
  return subject.length > 200 ? 'long' : undefined;
}
