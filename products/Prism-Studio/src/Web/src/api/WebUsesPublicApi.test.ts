// @vitest-environment node
// The client calls nothing undescribed (L10, section 16; STU-API-1): every path its code names is in openapi/v1.json or in pending.ts.
import { describe, expect, it } from 'vitest';
import { describedPaths, requestedPaths, shape } from '@/test/contract';
import { pendingRoutes } from './pending';

describe('the client uses the public API', () => {
  it('every path the client requests is described or pending', () => {
    const known = new Set([...describedPaths(), ...pendingRoutes.map((r) => shape(r.path))]);
    const requested = requestedPaths();
    expect(requested.length).toBeGreaterThan(0);
    const unknown = requested.filter((r) => !known.has(shape(r.path))).map((r) => `${r.path} in ${r.file}`);
    expect(unknown).toEqual([]);
  });
});
