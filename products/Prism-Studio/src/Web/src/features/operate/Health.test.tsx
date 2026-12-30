// Health (design 12, section 6.11; design 09, section 2.5): each component by its name for people, reachable, at which version, supported,
// optional or not, and what a degraded one affects; Studio's own checks; read again on asking; a failure said in words; and the banner of a
// degraded component linking to this page. An audit export's file is fetched through the client and an expired one said so.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { problem } from '@/mocks/handlers';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';
import { operateTiming } from './OperateArea';

const degraded = {
  status: 'degraded', checkedAt: '2026-12-24T10:00:00Z', checks: [{ name: 'audit-outbox', status: 'degraded', summary: '12 audit records are waiting to be written.' }],
  components: [
    { name: 'prism-gateway', status: 'degraded', reachable: true, version: '1.8.0', supported: false, required: true, detail: 'Version 1.8.0 is not one this Studio was tested against.', affects: ['Answers from models'] },
    { name: 'prism-agents', status: 'healthy', reachable: true, version: '3.4.1', supported: true, required: true, affects: [] },
  ],
};

describe('Health', () => {
  it('shows each component by name with its version, Studio\'s checks, and reads them again', async () => {
    const { user } = renderApp('/w/default/operate/health');
    const rag = await screen.findByRole('group', { name: 'Prism-RAG' });
    expect(rag).toHaveTextContent('version 5.0.3');
    expect(rag).toHaveTextContent('Optional: Studio works without it.');
    expect(screen.getByRole('group', { name: 'Prism Gateway' })).not.toHaveTextContent('Optional');
    expect(screen.getByText('Everything is working.')).toBeInTheDocument();
    expect(screen.getByRole('list', { name: "Studio's own checks" })).toHaveTextContent('Audit outbox');
    server.use(http.get(/\/system\/health$/, () => HttpResponse.json(degraded)));
    await user.click(screen.getByRole('button', { name: 'Check again' }));
    expect(await screen.findByText("Some parts aren't working as they should.")).toBeInTheDocument();
    const gateway = screen.getByRole('group', { name: 'Prism Gateway' });
    expect(gateway).toHaveTextContent('not a supported version');
    expect(gateway).toHaveTextContent('Version 1.8.0 is not one this Studio was tested against.');
    expect(gateway).toHaveTextContent('Affects: Answers from models');
    expect(screen.getByRole('list', { name: "Studio's own checks" })).toHaveTextContent('12 audit records are waiting to be written.');
  });

  it('says so when health cannot be read', async () => {
    server.use(http.get(/\/system\/health$/, () => problem('studio.auth.forbidden', 'The health page is for the workspace\'s members.', 403)));
    renderApp('/w/default/operate/health');
    expect(await screen.findByRole('alert')).toHaveAttribute('data-code', 'studio.auth.forbidden');
  });

  it('links the banner of a degraded component to the health page', async () => {
    server.use(http.get(/\/system\/health$/, () => HttpResponse.json(degraded)));
    const { user, router } = renderApp('/w/default/runs');
    await user.click(await screen.findByRole('link', { name: "See what's affected" }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/operate/health'));
    expect(await screen.findByRole('group', { name: 'Prism Gateway' })).toHaveTextContent('Affects: Answers from models');
    expect(screen.queryByRole('link', { name: "See what's affected" })).not.toBeInTheDocument();
  });
});

describe('Audit export', () => {
  const before = operateTiming.pollMs;
  beforeEach(() => { operateTiming.pollMs = 20; });
  afterEach(() => { operateTiming.pollMs = before; vi.restoreAllMocks(); });

  it('downloads a finished export\'s file through the client, and says so when it has expired', async () => {
    Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:mock'), revokeObjectURL: vi.fn() });
    const names: string[] = [];
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) { names.push(this.download); });
    const { user } = renderApp('/w/default/operate/audit');
    await screen.findByRole('table', { name: 'Audit records' });
    await user.click(screen.getByRole('button', { name: 'Export' }));
    const link = await screen.findByRole('link', { name: 'Download' });
    expect(link.closest('[class*="MessageBar"]') ?? document.body).toHaveTextContent(/kept until/);
    await user.click(link);
    await waitFor(() => expect(names).toHaveLength(1));
    expect(names[0]).toMatch(/^audit-default-.+\.jsonl$/);

    server.use(http.get(/\/exports\/[^/]+\.jsonl$/, () => problem('studio.not_found', 'There is no such export, or it has expired.')));
    await user.click(link);
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText("This doesn't exist, or you can't see it.")).toBeInTheDocument();
    expect(names).toHaveLength(1);
  });
});
