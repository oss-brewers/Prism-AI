// @vitest-environment node
// The directory's answers as the screens take them: a token's state worked out from its times, a count as a number, a group's roles by
// workspace, an account with what the server may leave out, and the end of a chosen day as the instant the server takes.
import { describe, expect, it } from 'vitest';
import { asAdminUser, asDirectoryGroup, asProvisioningToken, endOfDay, roleTextKey } from './directory';

const token = { id: '0190f0aa-0000-7000-8000-00000005c101', name: 'Company directory', prefix: 'Qm4tT9xKp2Lw', createdAt: '2026-12-01T10:00:00Z', expiresAt: null, lastUsedAt: null, revokedAt: null };
const now = Date.parse('2026-12-24T10:00:00Z');

describe('the directory', () => {
  it('says a token is active, expired or revoked, revoked first', () => {
    expect(asProvisioningToken(token, now).state).toBe('active');
    expect(asProvisioningToken({ ...token, expiresAt: '2027-01-01T00:00:00Z' }, now).state).toBe('active');
    expect(asProvisioningToken({ ...token, expiresAt: '2026-12-24T10:00:00Z' }, now).state).toBe('expired');
    expect(asProvisioningToken({ ...token, expiresAt: '2026-12-02T00:00:00Z', revokedAt: '2026-12-03T00:00:00Z' }, now).state).toBe('revoked');
  });

  it('takes a group with its count as a number, and one made in Studio without a provider id', () => {
    expect(asDirectoryGroup({ id: 'g1', displayName: 'Engineering', externalId: 'engineering', memberCount: '14' })).toEqual({ id: 'g1', name: 'Engineering', externalId: 'engineering', members: 14, roles: [] });
    expect(asDirectoryGroup({ id: 'g2', displayName: 'support', externalId: null, memberCount: 1 }).externalId).toBeNull();
  });

  it('takes a group\'s roles by the workspace\'s name, and none from a server that sends none', () => {
    const group = { id: 'g1', displayName: 'Engineering', externalId: 'engineering', memberCount: 14 };
    expect(asDirectoryGroup({ ...group, roles: [{ workspace: 'labs', name: 'Labs', role: 'viewer' }, { workspace: 'default', name: 'Customer care', role: 'builder' }] }).roles)
      .toEqual([{ workspace: 'default', name: 'Customer care', role: 'builder' }, { workspace: 'labs', name: 'Labs', role: 'viewer' }]);
    expect(asDirectoryGroup({ ...group, roles: null }).roles).toEqual([]);
    expect(roleTextKey('admin')).toBe('role.admin');
    expect(roleTextKey('auditor')).toBeUndefined();
  });

  it('takes an account with its second factors, its sessions as a number and its workspaces by name', () => {
    const view = {
      id: 'u1', name: 'Sam Okafor', email: 'sam@example.test', state: 'active', isOperator: false, mfa: { enrolled: true, methods: ['totp', 'recovery'] }, createdAt: '2026-12-01T10:00:00Z',
      workspaces: [{ id: 'w2', slug: 'finance', name: 'Finance operations', role: 'owner' }, { id: 'w1', slug: 'default', name: 'Customer care', role: 'builder' }],
      lastSignInAt: '2026-12-20T10:00:00Z', emailConfirmed: true, provisioned: true, sessions: '2',
    };
    expect(asAdminUser(view)).toEqual({
      id: 'u1', name: 'Sam Okafor', email: 'sam@example.test', emailConfirmed: true, state: 'active', isOperator: false, secondFactors: ['totp', 'recovery'], provisioned: true, sessions: 2,
      createdAt: '2026-12-01T10:00:00Z', lastSignInAt: '2026-12-20T10:00:00Z',
      workspaces: [{ slug: 'default', name: 'Customer care', role: 'builder' }, { slug: 'finance', name: 'Finance operations', role: 'owner' }],
    });
    // What the server may leave out: never signed in, nothing confirmed, not provisioned, no session; a state not known here offers nothing an active account is offered.
    const bare = asAdminUser({ id: 'u2', name: 'Noor', email: 'noor@example.test', state: 'locked', isOperator: false, mfa: { enrolled: false, methods: [] }, createdAt: '2026-12-01T10:00:00Z', workspaces: [] });
    expect(bare).toMatchObject({ state: 'disabled', lastSignInAt: null, emailConfirmed: false, provisioned: false, sessions: 0, secondFactors: [] });
    expect(asAdminUser({ ...view, state: 'deleted' }).state).toBe('deleted');
  });

  it('turns a chosen day into the end of that day, and nothing else into a time', () => {
    const end = new Date(endOfDay('2027-03-09')!);
    expect([end.getFullYear(), end.getMonth(), end.getDate(), end.getHours(), end.getMinutes()]).toEqual([2027, 2, 9, 23, 59]);
    expect(endOfDay('')).toBeUndefined();
    expect(endOfDay('next week')).toBeUndefined();
  });
});
