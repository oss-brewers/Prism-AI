// The directory as the deployment's operator reads it (L08, sections 2 and 3.2): every account, the groups the identity providers provisioned
// with the role each holds in a workspace, and the provisioning (SCIM) tokens an identity provider calls Studio with. The generated schema
// types a 32-bit count as text or a number; the screens take numbers. A token's state is worked out here: revoked wins over expired, and
// both over active.
import type { components } from './schema.gen';

type Schemas = components['schemas'];

/** The text of each workspace role Studio knows, by the word the server sends; a role it does not know is shown as sent. */
export const roleTextKeys = { owner: 'role.owner', admin: 'role.admin', builder: 'role.builder', viewer: 'role.viewer' } as const;

export function roleTextKey(role: string): (typeof roleTextKeys)[keyof typeof roleTextKeys] | undefined {
  return role in roleTextKeys ? roleTextKeys[role as keyof typeof roleTextKeys] : undefined;
}

/** The role a group's members hold in one workspace. */
export interface GroupRole {
  /** The workspace's slug. */
  workspace: string;
  /** The workspace's name. */
  name: string;
  role: string;
}

/** A group of the directory, with how many people the identity provider put in it and the role it holds in each workspace that gave it one. */
export interface DirectoryGroup {
  id: string;
  name: string;
  /** The identity provider's own id for it; null for a group made in Studio. */
  externalId: string | null;
  members: number;
  /** By the workspace's name; empty for a group no workspace gave a role, and for a server that does not send them. */
  roles: GroupRole[];
}

export function asDirectoryGroup(v: Schemas['GroupResponse']): DirectoryGroup {
  const roles = (v.roles ?? []).map((r) => ({ workspace: r.workspace, name: r.name, role: r.role })).sort((a, b) => a.name.localeCompare(b.name));
  return { id: v.id, name: v.displayName, externalId: v.externalId ?? null, members: Number(v.memberCount ?? 0), roles };
}

export type AccountState = 'active' | 'disabled' | 'deleted';

/** An account as the operator reads it (design 12, section 6.13). */
export interface AdminUser {
  /** The id `GET /me` gives the person themselves. */
  id: string;
  name: string;
  email: string;
  emailConfirmed: boolean;
  state: AccountState;
  isOperator: boolean;
  /** The second factors the account has (`totp`, `passkey`, `recovery`); empty for none. */
  secondFactors: string[];
  /** An identity provider provisions the account over SCIM, and changes it again at its next synchronisation. */
  provisioned: boolean;
  /** The sessions open now. */
  sessions: number;
  createdAt: string;
  /** Null for a person who never signed in. */
  lastSignInAt: string | null;
  /** The workspaces the person belongs to, by name, with their strongest role in each. */
  workspaces: { slug: string; name: string; role: string }[];
}

export function asAdminUser(v: Schemas['AdminUserView']): AdminUser {
  return {
    id: v.id, name: v.name, email: v.email, emailConfirmed: v.emailConfirmed ?? false,
    // A state this client does not know is shown as disabled: nothing is offered that the server would refuse for an account that works.
    state: v.state === 'active' || v.state === 'deleted' ? v.state : 'disabled',
    isOperator: v.isOperator,
    secondFactors: v.mfa.enrolled ? [...v.mfa.methods] : [],
    provisioned: v.provisioned ?? false,
    sessions: Number(v.sessions ?? 0),
    createdAt: v.createdAt,
    lastSignInAt: v.lastSignInAt ?? null,
    workspaces: v.workspaces.map((w) => ({ slug: w.slug, name: w.name, role: w.role })).sort((a, b) => a.name.localeCompare(b.name)),
  };
}

export type ProvisioningTokenState = 'active' | 'expired' | 'revoked';

/** A provisioning token without its secret, which Studio keeps only a hash of. */
export interface ProvisioningToken {
  id: string;
  name: string;
  prefix: string;
  createdAt: string;
  expiresAt: string | null;
  lastUsedAt: string | null;
  revokedAt: string | null;
  state: ProvisioningTokenState;
}

export function asProvisioningToken(v: Schemas['ScimTokenResponse'], now: number = Date.now()): ProvisioningToken {
  const expiresAt = v.expiresAt ?? null;
  const revokedAt = v.revokedAt ?? null;
  const state: ProvisioningTokenState = revokedAt !== null ? 'revoked' : expiresAt !== null && Date.parse(expiresAt) <= now ? 'expired' : 'active';
  return { id: v.id, name: v.name, prefix: v.prefix, createdAt: v.createdAt, expiresAt, lastUsedAt: v.lastUsedAt ?? null, revokedAt, state };
}

/** The end of a chosen day in the person's own time, as the instant the server takes; undefined for no day or one that is not a date. */
export function endOfDay(day: string): string | undefined {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(day.trim());
  if (!match) return undefined;
  const at = new Date(Number(match[1]), Number(match[2]) - 1, Number(match[3]), 23, 59, 59);
  return Number.isNaN(at.getTime()) ? undefined : at.toISOString();
}
