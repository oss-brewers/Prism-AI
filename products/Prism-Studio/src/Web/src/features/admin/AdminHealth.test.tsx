// Health and usage in Admin (design 12, section 6.13): the operator reads the deployment's health by their own routes, whether or not they
// belong to a workspace, with the deployment's checks and no workspace's; a server from before those routes is read through a workspace of
// the operator, which is said, and an operator who belongs to none is told why; usage across workspaces says calls and tokens beside a cost
// in the ledger's currency, an unknown cost said as such.
import { screen, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { afterEach, describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { problem } from '@/mocks/handlers';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

/** The paths asked for while a test runs, to say which route answered. */
function asked(): string[] {
  const paths: string[] = [];
  server.events.on('request:start', ({ request }) => { paths.push(new URL(request.url).pathname); });
  return paths;
}

const missing = () => new HttpResponse(null, { status: 404 });

describe('AdminHealth', () => {
  afterEach(() => { server.events.removeAllListeners(); });

  it('shows the deployment\'s components and checks by the operator\'s own routes, with no workspace to choose', async () => {
    const paths = asked();
    renderApp('/admin/health');
    expect(await screen.findByRole('group', { name: 'Prism Gateway' })).toHaveTextContent('version 1.9.2');
    expect(screen.getByText('Everything is working.')).toBeInTheDocument();
    const checks = screen.getByRole('list', { name: "Studio's own checks" });
    expect(checks).toHaveTextContent('Audit outbox');
    expect(checks).toHaveTextContent('Artefact reader');
    // The deployment's checks only: a workspace's provisioning is on that workspace's page.
    expect(within(checks).getAllByRole('listitem')).toHaveLength(2);
    expect(checks).not.toHaveTextContent('Provisioning');
    expect(paths).toContain('/api/v1/admin/health');
    expect(paths).toContain('/api/v1/admin/components');
    // The shell reads its own workspace's health for its banner; the tab asks for no workspace's list of components.
    expect(paths.filter((p) => p.endsWith('/system/components'))).toEqual([]);
    expect(screen.queryByRole('combobox')).not.toBeInTheDocument();
    expect(screen.queryByText(/^Read through/)).not.toBeInTheDocument();
  });

  it('reads health for an operator who belongs to no workspace', async () => {
    const me = db.list('me')[0]!;
    server.use(http.get(`${testOrigin}/api/v1/me`, () => HttpResponse.json({ ...me, workspaces: [] })));
    renderApp('/admin/health');
    expect(await screen.findByRole('group', { name: 'Prism Gateway' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Check again' })).toBeInTheDocument();
  });

  it('reads through a workspace of the operator when the server has no route for an operator, and says so', async () => {
    server.use(http.get(`${testOrigin}/api/v1/admin/health`, missing), http.get(`${testOrigin}/api/v1/admin/components`, missing));
    const paths = asked();
    renderApp('/admin/health');
    expect(await screen.findByRole('group', { name: 'Prism Gateway' })).toHaveTextContent('version 1.9.2');
    expect(screen.getByText(/^Read through Customer care, because this server is older/)).toBeInTheDocument();
    expect(paths).toContain('/api/v1/workspaces/default/system/health');
    expect(paths).toContain('/api/v1/workspaces/default/system/components');
    // That workspace's own checks come with it.
    expect(screen.getByRole('list', { name: "Studio's own checks" })).toHaveTextContent('Provisioning');
  });

  it('tells an operator of an older server who belongs to no workspace why there is nothing to read', async () => {
    const me = db.list('me')[0]!;
    server.use(
      http.get(`${testOrigin}/api/v1/me`, () => HttpResponse.json({ ...me, workspaces: [] })),
      http.get(`${testOrigin}/api/v1/admin/health`, missing), http.get(`${testOrigin}/api/v1/admin/components`, missing),
    );
    renderApp('/admin/health');
    expect(await screen.findByText('Health is read through a workspace')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Check again' })).not.toBeInTheDocument();
  });

  it('says a refusal in words, and does not read through a workspace instead', async () => {
    server.use(http.get(`${testOrigin}/api/v1/admin/health`, () => problem('studio.auth.forbidden', "Only the deployment's operator may do this.", 403)));
    renderApp('/admin/health');
    expect(await screen.findByText("You don't have permission to do this.")).toBeInTheDocument();
    expect(screen.queryByRole('group', { name: 'Prism Gateway' })).not.toBeInTheDocument();
    expect(screen.queryByText(/^Read through/)).not.toBeInTheDocument();
  });

  it('says so when health cannot be read, and reads it again on asking', async () => {
    server.use(http.get(`${testOrigin}/api/v1/admin/health`, () => problem('studio.plane.unavailable', 'A component did not answer.', 503), { once: true }));
    const { user } = renderApp('/admin/health');
    await user.click(await screen.findByRole('button', { name: 'Try again' }));
    expect(await screen.findByRole('group', { name: 'Prism Gateway' })).toBeInTheDocument();
  });
});

describe('AdminUsage', () => {
  it('shows each workspace\'s calls, tokens and cost, and an unknown cost as unknown', async () => {
    renderApp('/admin/usage');
    const table = await screen.findByRole('table', { name: 'Usage across workspaces' });
    const care = within(table).getAllByRole('row').find((r) => r.textContent?.includes('Customer care'))!;
    expect(care).toHaveTextContent('3,400');
    expect(care).toHaveTextContent('1,440,000');
    expect(care).toHaveTextContent('£182.40');
    expect(within(table).getAllByRole('row').find((r) => r.textContent?.includes('Finance operations'))).toHaveTextContent('unknown (12 calls unpriced)');
  });

  it('shows a cost in the currency the ledger gave it', async () => {
    server.use(http.get(`${testOrigin}/api/v1/admin/usage`, () => HttpResponse.json({ items: [{ key: 'default', label: 'Customer care', currency: 'EUR', cost: '12.5', calls: 3, inputTokens: 10, outputTokens: 5, unpricedCalls: 0 }] })));
    renderApp('/admin/usage');
    const table = await screen.findByRole('table', { name: 'Usage across workspaces' });
    expect(table).toHaveTextContent('€12.50');
  });
});
