import { afterEach, describe, expect, it, vi } from 'vitest';

// The router reads Vite's BASE_URL when it loads, so each case loads it afresh under a stubbed base.
async function routerUnder(base: string) {
  vi.resetModules();
  vi.stubEnv('BASE_URL', base);
  return import('../router');
}

afterEach(() => {
  vi.unstubAllEnvs();
  window.history.replaceState(null, '', '/');
});

describe('the router under a base path', () => {
  it('writes and reads paths under /console/, a request id with its slashes included', async () => {
    const router = await routerUnder('/console/');
    expect(router.href('/runs')).toBe('/console/runs');
    router.navigate(router.approvalHref('run_1', 'run_1/2/call_1'));
    expect(window.location.pathname).toBe('/console/approvals/run_1/run_1%2F2%2Fcall_1');
    expect(router.matchRoute(router.currentPath())).toEqual({ name: 'approval', run: 'run_1', request: 'run_1/2/call_1' });
  });

  it('treats the base itself, with or without its slash, as the approvals', async () => {
    const router = await routerUnder('/console/');
    window.history.replaceState(null, '', '/console');
    expect(router.currentPath()).toBe('/');
    window.history.replaceState(null, '', '/console/');
    expect(router.matchRoute(router.currentPath())).toEqual({ name: 'approvals' });
  });

  it('matches the console routes and refuses the rest', async () => {
    const router = await routerUnder('/');
    expect(router.matchRoute('/questions')).toEqual({ name: 'questions' });
    expect(router.matchRoute('/runs/run_1.x')).toEqual({ name: 'run', run: 'run_1.x' });
    expect(router.matchRoute('/tenants/acme')).toEqual({ name: 'tenant', tenant: 'acme' });
    expect(router.matchRoute('/tenant')).toEqual({ name: 'my-tenant', section: 'settings' });
    expect(router.matchRoute('/tenant/quotas')).toEqual({ name: 'my-tenant', section: 'quotas' });
    expect(router.matchRoute('/tenant/unknown')).toEqual({ name: 'not-found' });
    expect(router.matchRoute('/runs/%E0%A4%A')).toEqual({ name: 'not-found' });
    expect(router.matchRoute('/elsewhere')).toEqual({ name: 'not-found' });
  });
});
