// The run list (design 12, section 6.8; STU-RUN-6): its filters in the address, and an unknown cost shown as "—", never as zero.
import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { renderApp } from '@/test/render';
import { costText } from './RunsArea';

const rowOf = (id: string) => screen.getAllByRole('row').find((r) => within(r).queryByRole('link', { name: id }))!;

describe('RunList', () => {
  it('never shows an unknown cost as zero', async () => {
    renderApp('/w/default/runs');
    await screen.findByRole('link', { name: 'run_02' });
    expect(rowOf('run_02')).toHaveTextContent('£0.0042');
    expect(rowOf('run_01')).toHaveTextContent('—');
    expect(rowOf('run_01')).not.toHaveTextContent('£0.00');
    expect(costText(undefined)).toBe('—');
    expect(costText({ currency: 'GBP' })).toBe('—');
    expect(costText({ cost: '', currency: 'GBP' })).toBe('—');
    expect(costText({ cost: '0', currency: 'GBP' })).toBe('£0.00');
  });

  it('keeps its filters in the address and applies them', async () => {
    const { user, router } = renderApp('/w/default/runs');
    await screen.findByRole('link', { name: 'run_02' });
    await user.selectOptions(screen.getByRole('combobox', { name: 'Status' }), 'failed');
    await waitFor(() => expect(router.state.location.search).toContain('status=failed'));
    await waitFor(() => expect(screen.queryByRole('link', { name: 'run_02' })).not.toBeInTheDocument());
    expect(screen.getByRole('link', { name: 'run_03' })).toBeInTheDocument();
    await user.selectOptions(screen.getByRole('combobox', { name: 'Status' }), '');
    await user.selectOptions(screen.getByRole('combobox', { name: 'Mode' }), 'test');
    await waitFor(() => expect(screen.getByRole('link', { name: 'run_04' })).toBeInTheDocument());
    expect(screen.queryByRole('link', { name: 'run_02' })).not.toBeInTheDocument();
    expect(router.state.location.search).toContain('mode=test');
  });

  it('opens with the filters of its address', async () => {
    renderApp('/w/default/runs?app=support-chat');
    expect(await screen.findByRole('link', { name: 'run_01' })).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('link', { name: 'run_02' })).not.toBeInTheDocument());
    expect(screen.getByRole('combobox', { name: 'App' })).toHaveValue('support-chat');
  });
});
