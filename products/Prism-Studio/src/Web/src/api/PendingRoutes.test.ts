// @vitest-environment node
// The pending routes and the committed description held in step (L10, section 3.2; plan T13.1).
import { describe, expect, it } from 'vitest';
import { described, designLists, designRoutes, donePackages, shape } from '@/test/contract';
import { listAndTypesAgree, pendingRoutes } from './pending';

describe('pending routes', () => {
  it('no pending route is in openapi/v1.json: a served route moves out of pending.ts', () => {
    const served = described();
    const both = pendingRoutes.map((r) => `${r.method} ${shape(r.path)}`).filter((pair) => served.has(pair));
    expect(both).toEqual([]);
  });

  it('every pending route is one design 08 lists', () => {
    const patterns = designRoutes();
    expect(patterns.length).toBeGreaterThan(50);
    const unlisted = pendingRoutes.filter((r) => !designLists(r.path, patterns)).map((r) => `${r.method} ${r.path}`);
    expect(unlisted).toEqual([]);
  });

  it('each names a work package that is not done: a done package has moved its routes', () => {
    const done = donePackages();
    expect(done.size).toBeGreaterThan(0);
    for (const route of pendingRoutes) expect(route.servedBy).toMatch(/^T\d+\.\d+$/);
    const stale = pendingRoutes.filter((r) => done.has(r.servedBy)).map((r) => `${r.method} ${r.path} (${r.servedBy})`);
    expect(stale).toEqual([]);
  });

  it('no route is listed twice, and the list matches the types', () => {
    const pairs = pendingRoutes.map((r) => `${r.method} ${r.path}`);
    expect(new Set(pairs).size).toBe(pairs.length);
    expect(listAndTypesAgree).toBe(true);
  });

  it('the design check is not vacuous: a route design 08 does not list is caught', () => {
    expect(designLists('/api/v1/workspaces/{workspace}/teleport')).toBe(false);
    expect(designLists('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:validate')).toBe(true);
  });
});
