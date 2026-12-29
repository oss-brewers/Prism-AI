// MarkdownView reads GitHub's tables, strikethrough and task lists (remark-gfm) within its fixed list of elements: a model's table is a table,
// a task list's boxes are dropped with the rest of what the list leaves out, and an address in plain text becomes a link only when it is web or mail.
import { screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { renderUi } from '@/test/render';
import { MarkdownView } from './MarkdownView';

describe('MarkdownView', () => {
  it('renders a table, strikethrough and a task list, and keeps out a task box', async () => {
    const text = ['| Order | State |', '| --- | :-: |', '| A-1009 | shipped |', '', '~~cancelled~~', '', '- [x] paid', '- [ ] sent'].join('\n');
    const { container } = renderUi(<MarkdownView>{text}</MarkdownView>);

    expect(await screen.findByRole('table')).toBeInTheDocument();
    expect(screen.getByRole('columnheader', { name: 'Order' })).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: 'shipped' })).toBeInTheDocument();
    expect(container.querySelector('del')?.textContent).toBe('cancelled');
    expect(container.querySelector('input')).toBeNull();
    expect(screen.getByText('paid')).toBeInTheDocument();
  });

  it('links a web address written as text, and not a script address', async () => {
    renderUi(<MarkdownView>{'See https://docs.example/returns and javascript:alert(1)'}</MarkdownView>);

    expect(await screen.findByRole('link', { name: 'https://docs.example/returns' })).toHaveAttribute('href', 'https://docs.example/returns');
    expect(screen.getAllByRole('link')).toHaveLength(1);
  });
});
