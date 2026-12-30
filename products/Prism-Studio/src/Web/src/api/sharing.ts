// Grants on resources (L08, sections 3.1 and 3.2; T4.3): a person or a directory group holds a role on one resource, beside what their role
// in the workspace gives them everywhere. A grant on a solution reaches its designs and its apps. An administrator or the owner grants on
// anything; whoever holds Owner on a resource by a grant grants on it. A grant to a person needs them to be a member of the workspace.
import type { components } from './schema.gen';

export type Grant = components['schemas']['GrantView'];

/** The roles a grant gives, weakest first: read and use; and edit, test and publish; and delete, set live and share. */
export const grantRoles = ['reader', 'editor', 'owner'] as const;
export type GrantRole = (typeof grantRoles)[number];

/**
 * The kinds of resource Studio decides by grants today: a solution, a design and an app (a design's and an app's parent is their solution),
 * and a context binding, named by its identifier, where Editor or Owner lets a person change the workspace's context whatever their role.
 * The server also stores grants on catalogue items (`tool`, `mcp_server`, `skill`, `prompt`, `sandbox_profile`), but no route reads them,
 * so the client offers no sharing there: it would promise what does not hold.
 */
export type ShareableKind = 'solution' | 'design' | 'app' | 'context_binding';

/** What a share panel is about: the resource as the server names it in a grant (its kind and its identifier: a solution's, a design's and an
 *  app's own id, never their slug; a context binding's identifier), and its name. */
export interface Shareable {
  kind: ShareableKind;
  id: string;
  name: string;
}

export function asGrantRole(role: string): GrantRole {
  return (grantRoles as readonly string[]).includes(role) ? (role as GrantRole) : 'reader';
}

/** Who a grant may be made to: a member of the workspace, or one of its directory groups. */
export interface GrantSubjectOption {
  kind: 'user' | 'group';
  id: string;
  name: string;
  detail?: string;
}

/** The option's value in a select: its kind and its identifier. */
export function subjectValue(subject: { kind: string; id: string }): string {
  return `${subject.kind}:${subject.id}`;
}
