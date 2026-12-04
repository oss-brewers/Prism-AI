import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { useSessionStore } from '@/api/client';
import { answer, signedIn } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { renderWithProviders } from '@/test/render';

import { EvaluationPanel, parseCases, percent } from './EvaluationPanel';

const set = {
  id: 'set1',
  dataset: 'ds1',
  name: 'Handbook',
  cases: [],
  runs: 2,
  createdAt: '2026-12-01T10:00:00Z',
  updatedAt: '2026-12-01T10:00:00Z',
};

function run(id: string, ranAt: string, recall: number) {
  return { id, set: 'set1', settings: {}, metrics: { k: 10, recall, mrr: 0.5, ndcg: 0.75 }, cases: [], ranAt };
}

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  signedIn();
  answer('get', '/api/v1/datasets/ds1/saved-queries', [
    {
      id: 'q1',
      dataset: 'ds1',
      name: 'Leave',
      question: 'How long is leave?',
      settings: {},
      createdAt: '2026-12-01T10:00:00Z',
    },
  ]);
  answer('get', '/api/v1/datasets/ds1/evaluation-sets', [set]);
});

describe('EvaluationPanelTests', () => {
  it('reads the cases one to a line, the question and the passage apart by a bar', () => {
    expect(parseCases('How long? | 25 days\nNo bar here\n | no question\nTwo? | first | second')).toEqual([
      { question: 'How long?', passages: ['25 days'] },
      { question: 'Two?', passages: ['first', 'second'] },
    ]);
    expect(percent(0.6667)).toBe('66.7 %');
  });

  it('saves the query with the settings, and loads and deletes a saved one', async () => {
    const saved = answer(
      'post',
      '/api/v1/datasets/ds1/saved-queries',
      { id: 'q2', dataset: 'ds1', name: 'Mine', question: 'Q?', settings: {}, createdAt: '2026-12-01T10:00:00Z' },
      201,
    );
    const removed = answer('delete', '/api/v1/datasets/ds1/saved-queries/q1', null, 204);
    const onLoad = vi.fn();
    const { container } = renderWithProviders(
      <EvaluationPanel dataset="ds1" question="Q?" settings={{ topN: 4 }} onLoad={onLoad} />,
    );

    await userEvent.type(screen.getByRole('textbox', { name: 'Name of the query' }), 'Mine');
    await userEvent.click(screen.getByRole('button', { name: 'Save this query' }));
    await waitFor(() => {
      expect(saved).toHaveLength(1);
    });
    expect(await saved[0]?.json()).toEqual({ name: 'Mine', question: 'Q?', settings: { topN: 4 } });

    const list = screen.getByRole('list', { name: 'Saved queries' });
    await userEvent.click(await within(list).findByRole('button', { name: 'Load' }));
    expect(onLoad).toHaveBeenCalledWith(expect.objectContaining({ question: 'How long is leave?' }));
    await userEvent.click(within(list).getByRole('button', { name: 'Delete' }));
    await waitFor(() => {
      expect(removed).toHaveLength(1);
    });
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('creates a set, runs it with the settings, shows its history, and compares two runs', async () => {
    const created = answer('post', '/api/v1/datasets/ds1/evaluation-sets', set, 201);
    answer('get', '/api/v1/datasets/ds1/evaluation-sets/set1/runs', [
      run('r2', '2026-12-02T10:00:00Z', 1),
      run('r1', '2026-12-01T10:00:00Z', 0.5),
    ]);
    const runs = answer(
      'post',
      '/api/v1/datasets/ds1/evaluation-sets/set1/runs',
      run('r3', '2026-12-03T10:00:00Z', 1),
      201,
    );
    answer('get', '/api/v1/datasets/ds1/evaluation-sets/set1/comparison', {
      base: 'r2',
      other: 'r1',
      baseMetrics: { k: 10, recall: 1, mrr: 0.5, ndcg: 0.75 },
      otherMetrics: { k: 10, recall: 0.5, mrr: 0.5, ndcg: 0.75 },
      cases: [{ case: 0, question: 'How long?', baseRank: 3, otherRank: 1, delta: 2 }],
    });
    renderWithProviders(<EvaluationPanel dataset="ds1" question="" settings={{ topN: 4 }} onLoad={vi.fn()} />);

    await userEvent.type(screen.getByRole('textbox', { name: 'Name of the set' }), 'Handbook');
    await userEvent.type(screen.getByRole('textbox', { name: /Cases/ }), 'How long? | 25 days');
    await userEvent.click(screen.getByRole('button', { name: 'Create the set with 1 case' }));
    await waitFor(() => {
      expect(created).toHaveLength(1);
    });
    expect(await created[0]?.json()).toEqual({
      name: 'Handbook',
      cases: [{ question: 'How long?', passages: ['25 days'] }],
    });

    await userEvent.click(screen.getByRole('button', { name: 'Run with these settings' }));
    await waitFor(() => {
      expect(runs).toHaveLength(1);
    });
    expect(await runs[0]?.json()).toEqual({ settings: { topN: 4 } });
    const history = await screen.findByRole('table', { name: 'History of runs' });
    expect(within(history).getByText('100.0 %')).toBeInTheDocument();
    expect(within(history).getByText('50.0 %')).toBeInTheDocument();

    const [first, other] = screen.getAllByRole('combobox').slice(-2);
    await userEvent.click(first ?? document.body);
    await userEvent.click((await screen.findAllByRole('option'))[0] ?? document.body);
    await userEvent.click(other ?? document.body);
    await userEvent.click((await screen.findAllByRole('option'))[1] ?? document.body);
    const comparison = await screen.findByRole('table', { name: 'Comparison of two runs' });
    expect(within(comparison).getByText('+2')).toBeInTheDocument();
  });
});
