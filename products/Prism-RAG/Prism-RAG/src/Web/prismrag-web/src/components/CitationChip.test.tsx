import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';

import type { SourceRef } from '@/api/assistants';
import { AppProviders } from '@/app/AppProviders';
import { findAccessibilityViolations } from '@/test/a11y';

import { CitationChip, CitationChips, SourceList } from './citations';
import { MarkdownView } from './MarkdownView';

function source(change: Partial<SourceRef> = {}): SourceRef {
  return {
    id: 1,
    kind: 'corpus',
    chunkId: 'c1',
    document: 'doc_1',
    documentName: 'Leave policy.pdf',
    dataset: 'ds1',
    pages: [3],
    positions: null,
    score: 0.9,
    sourceUrl: null,
    text: 'Annual leave is twenty-five days a year.',
    ...change,
  };
}

const references = [
  source(),
  source({ id: 2, chunkId: 'c2', documentName: 'Travel.pdf', pages: [1, 2], text: 'Travel is booked.' }),
];

describe('CitationChipTests', () => {
  it('places chips at the ends of the cited spans', () => {
    const text = 'Leave is 25 days. Travel is booked.';
    render(
      <AppProviders>
        <MarkdownView
          text={text}
          citations={[
            { end: 17, sources: [1] },
            { end: 35, sources: [2] },
          ]}
          renderCitation={(sources) => <CitationChips sources={sources} references={references} onOpen={vi.fn()} />}
        />
      </AppProviders>,
    );

    const paragraph = screen.getByRole('paragraph');
    const chips = within(paragraph).getAllByRole('button');
    expect(chips.map((chip) => chip.getAttribute('aria-label'))).toEqual([
      'Source 1: Leave policy.pdf',
      'Source 2: Travel.pdf',
    ]);
    // The first chip follows the first sentence, before the second begins.
    expect(paragraph.textContent).toBe('Leave is 25 days.1 Travel is booked.2');
  });

  it('shows the passage, document and page on hover', async () => {
    render(
      <AppProviders>
        <CitationChip source={1} reference={source()} onOpen={vi.fn()} />
      </AppProviders>,
    );

    await userEvent.hover(screen.getByRole('button', { name: 'Source 1: Leave policy.pdf' }));

    const popover = await screen.findByLabelText('Source 1', {}, { timeout: 5000 });
    expect(within(popover).getByText('Leave policy.pdf')).toBeInTheDocument();
    expect(within(popover).getByText('Page 3')).toBeInTheDocument();
    expect(within(popover).getByText('Annual leave is twenty-five days a year.')).toBeInTheDocument();
  });

  it('raises the open-source event on click, from a chip and from the list of sources', async () => {
    const onOpen = vi.fn();
    const { container } = render(
      <AppProviders>
        <CitationChip source={2} reference={references[1]} onOpen={onOpen} />
        <SourceList references={references} onOpen={onOpen} />
      </AppProviders>,
    );

    await userEvent.click(screen.getByRole('button', { name: 'Source 2: Travel.pdf' }));
    await userEvent.click(
      within(screen.getByRole('region', { name: 'Sources' })).getByRole('button', { name: 'Leave policy.pdf' }),
    );

    expect(onOpen.mock.calls.map(([reference]) => (reference as SourceRef).chunkId)).toEqual(['c2', 'c1']);
    expect(screen.getByText('Pages 1, 2')).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('shows no chip for a source the answer was not given, and says when a passage was not kept', async () => {
    render(
      <AppProviders>
        <CitationChips sources={[1, 9]} references={[source({ text: null })]} onOpen={vi.fn()} />
      </AppProviders>,
    );

    expect(screen.getAllByRole('button')).toHaveLength(1);
    await userEvent.hover(screen.getByRole('button'));
    expect(await screen.findByText('The passage was not kept with this answer.')).toBeInTheDocument();
  });
});
