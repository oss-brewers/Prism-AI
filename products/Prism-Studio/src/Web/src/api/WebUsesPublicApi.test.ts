// @vitest-environment node
// The client calls nothing undescribed (L10, section 16; STU-API-1): every path its code names is in openapi/v1.json, in pending.ts, or, for
// the Context area's forwarded calls, in the context component's own description; and none of those is one of its administration routes,
// which forwarding never carries (L06, section 7.2).
import { describe, expect, it } from 'vitest';
import { contextDescribedPaths, describedPaths, requestedPaths, shape } from '@/test/contract';
import { pendingRoutes } from './pending';

describe('the client uses the public API', () => {
  it('every path the client requests is described or pending', () => {
    const known = new Set([...describedPaths(), ...pendingRoutes.map((r) => shape(r.path)), ...contextDescribedPaths()]);
    const requested = requestedPaths();
    expect(requested.length).toBeGreaterThan(0);
    // The forwarding route itself (/context/{binding}/{**path}, design 08) is built in one place, api/client.ts.
    const forwarding = (path: string) => shape(path).startsWith(shape('/api/v1/workspaces/{}/context/{}'));
    const unknown = requested.filter((r) => !known.has(shape(r.path)) && !forwarding(r.path)).map((r) => `${r.path} in ${r.file}`);
    expect(unknown).toEqual([]);
  });

  it('calls the context component only through forwarding, and never its administration routes', () => {
    const context = contextDescribedPaths();
    const studio = new Set([...describedPaths(), ...pendingRoutes.map((r) => shape(r.path))]);
    const forwarded = requestedPaths().filter((r) => context.has(shape(r.path)) && !studio.has(shape(r.path)));
    expect(forwarded.length).toBeGreaterThan(0);
    expect(forwarded.every((r) => /[\\/](features[\\/]context|canvas)[\\/]/.test(r.file))).toBe(true);
    expect(forwarded.filter((r) => r.path.startsWith('/api/v1/admin/'))).toEqual([]);
  });
});
