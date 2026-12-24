import { render, screen, waitFor } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import { grammarOf, highlight } from './highlight';
import { MarkdownView, withChips } from './MarkdownView';

/** Markup that runs script in some browser when it is rendered as HTML; rendered here, every piece must stay inert. */
const xss = [
  '<script>alert(1)</script>',
  '<img src=x onerror="alert(1)">',
  '<a href="javascript:alert(1)">link</a>',
  '<svg onload=alert(1)>',
  '<iframe src="https://evil.example.com"></iframe>',
  '<div style="background:url(javascript:alert(1))">x</div>',
  '[click](javascript:alert(1))',
  '[click](JaVaScRiPt:alert(1))',
  '[data](data:text/html;base64,PHNjcmlwdD5hbGVydCgxKTwvc2NyaXB0Pg==)',
  '![img](javascript:alert(1))',
  '<object data="x.swf"></object>',
  '<form action="https://evil.example.com"><input></form>',
  // The fuller set of the security review (WP-9.10): other schemes, encodings, mutation and markup that loads or redirects.
  '[click](vbscript:msgbox(1))',
  '[click](&#106;avascript:alert(1))',
  '[click](java\tscript:alert(1))',
  '[click](  javascript:alert(1))',
  '[click][ref]\n\n[ref]: javascript:alert(1)',
  '<javascript:alert(1)>',
  '<a href="javas&#99;ript:alert(1)">x</a>',
  '<a href="data:text/html,<script>alert(1)</script>">x</a>',
  '![img](data:image/svg+xml;base64,PHN2ZyBvbmxvYWQ9YWxlcnQoMSk+)',
  '![img](https://example.com/x.png" onerror="alert(1))',
  '<math><mtext><table><mglyph><style><img src=x onerror=alert(1)>',
  '<noscript><p title="</noscript><img src=x onerror=alert(1)>">',
  '<details open ontoggle=alert(1)>x</details>',
  '<base href="javascript:/">',
  '<meta http-equiv="refresh" content="0;url=javascript:alert(1)">',
  '<link rel="stylesheet" href="https://evil.example.com/x.css">',
  '<template><script>alert(1)</script></template>',
  '<embed src="https://evil.example.com/x.swf">',
  '```html\n<script>alert(1)</script>\n```',
];

function inert(container: HTMLElement) {
  expect(
    container.querySelector(
      'script, iframe, object, embed, form, input, svg, style, base, meta, link, template, math, details',
    ),
  ).toBeNull();
  for (const element of container.querySelectorAll('*')) {
    for (const attribute of element.attributes) {
      expect(attribute.name.startsWith('on'), `${element.tagName} ${attribute.name}`).toBe(false);
      expect(attribute.value.toLowerCase().replace(/\s/g, '')).not.toMatch(/^(javascript|vbscript|data):/);
    }
  }
}

describe('MarkdownViewTests', () => {
  it('renders a script tag as text', () => {
    const { container } = render(<MarkdownView text={'Before <script>alert(1)</script> after'} />);

    expect(container.querySelector('script')).toBeNull();
    expect(screen.getByText(/<script>alert\(1\)<\/script>/)).toBeInTheDocument();
  });

  it('drops event-handler attributes: raw HTML is text, so no element carries one', () => {
    const { container } = render(
      <MarkdownView text={'<img src=x onerror="alert(1)"> and <b onclick="x()">bold</b>'} />,
    );

    expect(container.querySelector('img')).toBeNull();
    expect(container.querySelector('[onerror], [onclick]')).toBeNull();
    expect(screen.getByText(/onerror/)).toBeInTheDocument();
  });

  it('neutralises javascript: links, and opens safe links in a new tab without access to the page', () => {
    const { container } = render(
      <MarkdownView text={'[bad](javascript:alert(1)) and [good](https://example.com/leave)'} />,
    );

    const links = [...container.querySelectorAll('a')];
    expect(links.map((link) => link.getAttribute('href'))).toEqual(['https://example.com/leave']);
    expect(links[0]).toHaveAttribute('target', '_blank');
    expect(links[0]).toHaveAttribute('rel', 'noopener noreferrer');
    expect(screen.getByText('bad')).toBeInTheDocument();
  });

  it('highlights a code block once its grammar has loaded, as coloured text', async () => {
    const { container } = render(<MarkdownView text={'```ts\nconst days: number = 25;\n```'} />);

    const code = container.querySelector('code.language-ts');
    expect(code).not.toBeNull();
    await waitFor(
      () => {
        expect(code).toHaveAttribute('data-highlighted', 'true');
      },
      { timeout: 20_000 },
    );
    expect(code?.textContent).toBe('const days: number = 25;');
    expect(code?.querySelector('span[style*="color"]')).not.toBeNull();
  }, 30_000);

  it('leaves code of an unknown language plain, and inline code as code', async () => {
    const { container } = render(<MarkdownView text={'Use `npm ci`.\n\n```nolanguage\nplain text\n```'} />);

    expect(container.querySelector('p code')?.textContent).toBe('npm ci');
    await expect(highlight('plain text', 'nolanguage', false)).resolves.toBeUndefined();
    expect(container.querySelector('code.language-nolanguage')?.textContent).toBe('plain text');
    await expect(grammarOf('TS')).resolves.toBe('typescript');
    await expect(grammarOf('c#')).resolves.toBe('csharp');
  });

  it('renders a table', () => {
    render(<MarkdownView text={'| Type | Days |\n|---|---|\n| Annual | 25 |\n| Sick | 10 |'} />);

    expect(screen.getByRole('table')).toBeInTheDocument();
    expect(screen.getByRole('columnheader', { name: 'Days' })).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: '25' })).toBeInTheDocument();
  });

  it('keeps every piece of the XSS fixture set inert', () => {
    for (const piece of xss) {
      const { container, unmount } = render(<MarkdownView text={`Text ${piece} text`} />);
      inert(container);
      unmount();
    }
  });

  it('puts a chip at the end of each cited span, and none inside code', () => {
    const text = 'Leave is 25 days. Travel is booked. `code`';
    const marked = withChips(text, [
      { end: 17, sources: [1] },
      { end: 35, sources: [1, 2] },
      { end: 99, sources: [3] },
      { end: 5, sources: [] },
    ]);

    render(
      <MarkdownView
        text={text}
        citations={[
          { end: 17, sources: [1] },
          { end: 35, sources: [1, 2] },
        ]}
        renderCitation={(sources) => <button type="button">{`cite ${sources.join('+')}`}</button>}
      />,
    );

    expect(marked).toBe('Leave is 25 days.1 Travel is booked.1,2 `code`');
    expect(screen.getAllByRole('button').map((button) => button.textContent)).toEqual(['cite 1', 'cite 1+2']);
    expect(screen.getByText(/Leave is 25 days\./)).toBeInTheDocument();
  });

  it('removes a chip mark that falls inside code', () => {
    const { container } = render(
      <MarkdownView
        text={'`abc`'}
        citations={[{ end: 3, sources: [1] }]}
        renderCitation={() => <button type="button">chip</button>}
      />,
    );

    expect(container.querySelector('code')?.textContent).toBe('abc');
    expect(screen.queryByRole('button')).toBeNull();
  });
});
