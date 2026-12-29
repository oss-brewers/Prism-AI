// Usage (design 12, section 6.11; STU-OPS-2): a total with an unknown price says so and is never zero; a day without a price is drawn apart;
// the sums by each dimension, with the filters in the address.
import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { renderApp } from '@/test/render';
import { asUsagePoint, asUsageSum } from '@/api/usage';
import { costWithUnknown } from './OperateArea';

const t = ((k: string, v: { calls: string }) => (k.endsWith('unpricedOnly') ? `unknown (${v.calls})` : `plus ${v.calls}`)) as never;

describe('Usage', () => {
  it('says that a total has unknown prices, and never shows them as zero', async () => {
    const { container } = renderApp('/w/default/operate/usage');
    const total = await screen.findByLabelText('Total');
    expect(total).toHaveTextContent('Total: £5.40 · plus 60 unpriced calls');
    expect(screen.getByText('60 calls used a model without a price; their cost is not in the total.')).toBeInTheDocument();
    const table = await screen.findByRole('table', { name: 'Usage' });
    const llama = within(table).getAllByRole('row').find((r) => r.textContent?.includes('local/llama-4'))!;
    expect(llama).toHaveTextContent('unknown (60 calls unpriced)');
    expect(llama).not.toHaveTextContent('£0');
    // The day without a price is an outline marked "?", not a bar of zero.
    expect(container.querySelectorAll('[data-unpriced="true"]')).toHaveLength(1);
    expect(screen.getByRole('img', { name: /a day marked \? has calls whose price is unknown/ })).toBeInTheDocument();
  });

  it('sums by app and keeps the choice in the address', async () => {
    const { user, router } = renderApp('/w/default/operate/usage');
    await screen.findByRole('table', { name: 'Usage' });
    await user.selectOptions(screen.getByRole('combobox', { name: 'Summed by' }), 'app');
    await waitFor(() => expect(router.state.location.search).toContain('by=app'));
    const table = await screen.findByRole('table', { name: 'Usage' });
    await waitFor(() => expect(within(table).getByText('triage-api')).toBeInTheDocument());
    expect(within(table).getAllByRole('row').find((r) => r.textContent?.includes('support-chat'))).toHaveTextContent('£2.00 · plus 60 unpriced calls');
  });

  it('words a cost with unknown parts', () => {
    expect(costWithUnknown({ cost: null, unpricedCalls: 0 }, 'GBP', t)).toBe('—');
    expect(costWithUnknown({ cost: null, unpricedCalls: 3 }, 'GBP', t)).toBe('unknown (3)');
    expect(costWithUnknown({ cost: '0', unpricedCalls: 0 }, 'GBP', t)).toBe('£0.00');
    // The server's cost is null when any call had no price (T11.3); the part that had one is drawn with the unpriced calls beside it.
    expect(costWithUnknown({ cost: null, pricedCost: '2', unpricedCalls: 60 }, 'GBP', t)).toBe('£2.00 · plus 60');
    expect(costWithUnknown({ cost: null, pricedCost: null, unpricedCalls: 3 }, 'GBP', t)).toBe('unknown (3)');
  });

  it('reads the served sums with their counts as numbers and an unknown cost as null', () => {
    const view = { key: 'local/llama-4', label: 'local/llama-4', cost: null, pricedCost: null, calls: '3', inputTokens: 4100, outputTokens: '2100', unpricedCalls: 3 };
    expect(asUsageSum(view)).toEqual({ key: 'local/llama-4', label: 'local/llama-4', cost: null, pricedCost: null, calls: 3, inputTokens: 4100, outputTokens: 2100, unpricedCalls: 3 });
    expect(asUsagePoint({ ...view, key: '2026-12-26', day: '2026-12-26', currency: 'GBP', pricedCost: '0.004' })).toEqual({ day: '2026-12-26', cost: '0.004', currency: 'GBP', inputTokens: 4100, outputTokens: 2100, unpricedCalls: 3 });
  });
});
