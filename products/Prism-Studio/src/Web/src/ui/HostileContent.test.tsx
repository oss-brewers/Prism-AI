// HostileContent (L10, section 12; STU-SEC-6, STU-GOV-5): the corpus through MarkdownView leaves no element outside the list, no event
// handler, no style, no address that is not http(s) or mail, and nothing that loads.
import { screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { expectAccessible } from '@/test/a11y';
import { hostileCorpus } from '@/test/hostile';
import { renderUi } from '@/test/render';
import { allowedElements, MarkdownView } from './MarkdownView';

// What MarkdownView adds around the text it renders: its frame, links styled as Studio's, and the code block's own frame and buttons.
const frame = new Set(['div', 'span', 'button', 'svg', 'path', 'pre', 'code']);

function inspect(root: Element): string[] {
  const faults: string[] = [];
  for (const el of Array.from(root.querySelectorAll('*'))) {
    const tag = el.tagName.toLowerCase();
    if (!(allowedElements as readonly string[]).includes(tag) && !frame.has(tag)) faults.push(`element <${tag}>`);
    for (const attr of Array.from(el.attributes)) {
      if (/^on/i.test(attr.name)) faults.push(`handler ${attr.name} on <${tag}>`);
      if (['src', 'srcset', 'action', 'formaction', 'data', 'xlink:href', 'background', 'poster'].includes(attr.name)) faults.push(`loads ${attr.name} on <${tag}>`);
    }
    if (tag === 'a') {
      const href = el.getAttribute('href') ?? '';
      if (!/^(https?:|mailto:)/i.test(href)) faults.push(`address ${href}`);
      if (el.getAttribute('target') !== '_blank' || !/noopener/.test(el.getAttribute('rel') ?? '') || !/noreferrer/.test(el.getAttribute('rel') ?? '')) faults.push('link without a new tab, noopener and noreferrer');
    }
    const style = el.getAttribute('style');
    if (style !== null && tag !== 'span' && tag !== 'pre' && tag !== 'svg') faults.push(`style on <${tag}>`);
    if (el.id === 'main-content' || el.id.startsWith('studio-')) faults.push(`clobbering id ${el.id}`);
  }
  return faults;
}

describe('HostileContent', () => {
  it.each(hostileCorpus.map((text, i) => [i, text] as const))('renders item %i inert', (_, text) => {
    const { container } = renderUi(<MarkdownView>{text}</MarkdownView>);
    const root = container.querySelector('div > div') ?? container;
    expect(inspect(root)).toEqual([]);
    expect(container.innerHTML).not.toMatch(/javascript:|vbscript:|data:text\/html/i);
  });

  it('keeps what is meant: emphasis, lists, tables, links and code', async () => {
    renderUi(<MarkdownView>{'# Refund\n\n**Approved** for *order A-1009*.\n\n- one\n- two\n\nSee [the policy](https://example.com/policy).\n\n```json\n{"ok":true}\n```'}</MarkdownView>);
    expect(screen.queryByRole('heading', { level: 1 })).not.toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 3, name: 'Refund' })).toBeInTheDocument();
    expect(screen.getByText('Approved').tagName).toBe('STRONG');
    expect(screen.getAllByRole('listitem')).toHaveLength(2);
    const link = screen.getByRole('link', { name: 'the policy' });
    expect(link).toHaveAttribute('href', 'https://example.com/policy');
    expect(link).toHaveAttribute('rel', 'noopener noreferrer nofollow');
    expect(link).toHaveAttribute('target', '_blank');
    expect(screen.getByRole('region', { name: 'Code, json' })).toHaveTextContent('{"ok":true}');
    await expectAccessible();
  });
});
