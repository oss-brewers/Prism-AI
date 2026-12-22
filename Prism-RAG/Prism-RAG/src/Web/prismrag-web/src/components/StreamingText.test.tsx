import { act, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { completeSentences, StreamingText, streamingRenderMs } from './StreamingText';

describe('StreamingTextTests', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('appends deltas in order, and the final text equals their concatenation', () => {
    const deltas = ['Annual ', 'leave is ', 'twenty-five ', 'days.'];
    let text = '';
    const { rerender, container } = render(<StreamingText text={text} streaming render={(shown) => <p>{shown}</p>} />);
    const seen: string[] = [];
    for (const delta of deltas) {
      text += delta;
      rerender(<StreamingText text={text} streaming render={(shown) => <p>{shown}</p>} />);
      act(() => {
        vi.advanceTimersByTime(streamingRenderMs);
      });
      // While it streams the text is hidden from assistive technology, which reads the live region instead.
      seen.push(container.querySelector('p')?.textContent ?? '');
    }

    rerender(<StreamingText text={text} streaming={false} render={(shown) => <p>{shown}</p>} />);

    expect(seen).toEqual([
      'Annual ',
      'Annual leave is ',
      'Annual leave is twenty-five ',
      'Annual leave is twenty-five days.',
    ]);
    expect(screen.getByRole('paragraph')).toHaveTextContent(deltas.join(''));
  });

  it('re-renders at most once a period, however many deltas arrive', () => {
    const rendered: string[] = [];
    const render$ = (shown: string) => {
      rendered.push(shown);
      return <p>{shown}</p>;
    };
    let text = '';
    const { rerender } = render(<StreamingText text={text} streaming render={render$} />);
    rendered.length = 0;
    for (let index = 0; index < 20; index += 1) {
      text += `${String(index)} `;
      rerender(<StreamingText text={text} streaming render={render$} />);
    }

    // Twenty deltas in one period: the text shown has not changed yet.
    expect(new Set(rendered)).toEqual(new Set(['']));
    act(() => {
      vi.advanceTimersByTime(streamingRenderMs);
    });

    expect(rendered.at(-1)).toBe(text);
    expect(new Set(rendered).size).toBe(2);
  });

  it('announces complete sentences while streaming, and nothing once the text is read where it stands', () => {
    const { rerender, container } = render(<StreamingText text="Leave is 25 days. Travel is" streaming />);
    act(() => {
      vi.advanceTimersByTime(streamingRenderMs);
    });
    const live = container.querySelector('[aria-live="polite"]');

    expect(live).toHaveTextContent('Leave is 25 days.');
    expect(live?.textContent).not.toContain('Travel');
    rerender(<StreamingText text="Leave is 25 days. Travel is booked." streaming={false} />);
    expect(live).toBeEmptyDOMElement();
    expect(screen.getByText('Leave is 25 days. Travel is booked.')).toBeInTheDocument();
  });

  it('cuts a text at its last sentence end', () => {
    expect(completeSentences('One. Two! Three')).toBe('One. Two!');
    expect(completeSentences('No end yet')).toBe('');
    expect(completeSentences('Version 2.5 is out')).toBe('');
  });
});
