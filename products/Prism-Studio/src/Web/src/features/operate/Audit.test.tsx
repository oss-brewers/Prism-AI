// The audit records (design 12, section 6.11): filters in the address; an export followed as an operation to its download; the chain's
// verification said, intact or broken; evaluation runs with results case by case and a comparison; health by component.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';
import { operateTiming } from './OperateArea';

describe('Audit', () => {
  const before = operateTiming.pollMs;
  beforeEach(() => { operateTiming.pollMs = 20; });
  afterEach(() => { operateTiming.pollMs = before; });

  it('filters the records by action and person', async () => {
    const { user, router } = renderApp('/w/default/operate/audit');
    const table = await screen.findByRole('table', { name: 'Audit records' });
    expect(within(table).getAllByRole('row')).toHaveLength(4);
    await user.type(screen.getByRole('textbox', { name: 'Action' }), 'published');
    await waitFor(() => expect(within(screen.getByRole('table', { name: 'Audit records' })).getAllByRole('row')).toHaveLength(2));
    expect(router.state.location.search).toContain('action=published');
    expect(screen.getByRole('table', { name: 'Audit records' })).toHaveTextContent('Sam Okafor');
  });

  it('follows an export to its download, and says the chain is intact or where it breaks', async () => {
    const { user } = renderApp('/w/default/operate/audit');
    await screen.findByRole('table', { name: 'Audit records' });
    await user.click(screen.getByRole('button', { name: 'Export' }));
    expect(await screen.findByRole('link', { name: 'Download' })).toHaveAttribute('href', expect.stringMatching(/\/exports\/.+\.jsonl$/));
    await user.click(screen.getByRole('button', { name: 'Verify the chain' }));
    expect(await screen.findByText('The chain is intact: 3 records checked.')).toBeInTheDocument();
    server.use(http.post(/\/audit:verify$/, () => HttpResponse.json({ valid: false, checked: 2, firstBreak: 'au2' })));
    await user.click(screen.getByRole('button', { name: 'Verify the chain' }));
    expect(await screen.findByText('The chain is broken at au2 (2 records checked).')).toBeInTheDocument();
  });

  it('runs an evaluation with its progress, shows results case by case and compares two runs', async () => {
    const { user } = renderApp('/w/default/operate/evaluation');
    const results = await screen.findByRole('region', { name: 'Run of version 8' });
    expect(results).toHaveTextContent('2 of 3 passed');
    expect(await within(results).findByRole('list', { name: 'Cases' })).toHaveTextContent('Missed the cancellation');
    await user.click(screen.getByRole('button', { name: 'Compare' }));
    const comparison = await screen.findByRole('list', { name: 'Comparison' });
    expect(comparison).toHaveTextContent('Now passes');
    await user.type(screen.getByRole('spinbutton', { name: 'Version to evaluate' }), '9');
    await user.click(screen.getByRole('button', { name: 'Run' }));
    const running = await screen.findByRole('region', { name: 'Run of version 9' });
    await waitFor(() => expect(running).toHaveTextContent('3 of 3 passed'), { timeout: 5000 });
  });

  it('shows health by component with what a degraded one affects', async () => {
    server.use(http.get(/\/system\/health$/, () => HttpResponse.json({ status: 'degraded', components: [
      { name: 'Prism Gateway', status: 'degraded', reachable: true, version: '1.9.2', supported: true, affects: ['model calls', 'the playground'] },
      { name: 'Prism-Agents', status: 'healthy', reachable: true, version: '3.4.1', supported: true },
    ] })));
    renderApp('/w/default/operate/health');
    const gateway = await screen.findByRole('group', { name: 'Prism Gateway' });
    expect(gateway).toHaveTextContent('Affects: model calls, the playground');
    expect(gateway).toHaveTextContent('version 1.9.2');
  });
});
