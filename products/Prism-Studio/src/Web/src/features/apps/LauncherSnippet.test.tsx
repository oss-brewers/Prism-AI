// The launcher's snippet (T9.2; design 06, section 7.1): the script tag as Studio's launcher script reads it, with the hash Studio serves; on
// a chat app's Access tab with a placeholder for the token, and with the token itself in the dialog that shows a new one once; nothing of it
// stays after the dialog closes; a failure to read the hash is said, and read again on asking; an app that is not a chat has no launcher.
import { screen, waitFor, within } from '@testing-library/react';
import { http } from 'msw';
import { describe, expect, it } from 'vitest';
import { problem } from '@/mocks/handlers';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';
import { launcherSnippet, tokenPlaceholder } from './LauncherSnippet';

const launcher = { src: '/api/v1/public/launcher.js', integrity: 'sha384-abc' };

describe('LauncherSnippet', () => {
  it('writes the script tag with the attributes the launcher reads', () => {
    const token = `pet_${'a1b2c3d4e5f6'}_${'A'.repeat(43)}`;
    const snippet = launcherSnippet('https://studio.example', launcher, token, 'Help & "advice"');
    expect(snippet.split('\n')).toEqual([
      '<script src="https://studio.example/api/v1/public/launcher.js"',
      '  integrity="sha384-abc"',
      '  crossorigin="anonymous"',
      `  data-token="${token}"`,
      '  data-title="Help &amp; &quot;advice&quot;"',
      '  async></script>',
    ]);
    // As a browser reads it: the launcher takes data-token and data-title from the script's own attributes, and its origin from src.
    const parsed = new DOMParser().parseFromString(snippet, 'text/html').querySelector('script')!;
    expect(parsed.getAttribute('data-token')).toMatch(/^pet_[a-z0-9]{12}_[A-Za-z0-9_-]{43}$/);
    expect(parsed.getAttribute('data-title')).toBe('Help & "advice"');
    expect(new URL(parsed.getAttribute('src')!).origin).toBe('https://studio.example');
    expect(parsed.getAttribute('integrity')).toBe('sha384-abc');
    expect(parsed.getAttribute('crossorigin')).toBe('anonymous');
    expect(parsed.hasAttribute('async')).toBe(true);
  });

  it('shows the snippet on a chat app\'s Access tab with a placeholder for the token, and a copy button', async () => {
    renderApp('/w/default/apps/support-chat/access');
    const group = await screen.findByRole('group', { name: 'Chat button for your site' });
    const code = await within(group).findByRole('region', { name: 'Code, html' });
    expect(code).toHaveTextContent(`<script src="${window.location.origin}/api/v1/public/launcher.js" integrity="sha384-`);
    expect(code).toHaveTextContent(`data-token="${tokenPlaceholder}"`);
    expect(code).toHaveTextContent('data-title="Support chat"');
    expect(within(group).getByRole('button', { name: 'Copy code' })).toBeInTheDocument();
    expect(group).toHaveTextContent('A token\'s value is shown once, when it is made.');
  });

  it('carries a new token in the dialog that shows it once, and keeps nothing of it after', async () => {
    const { user } = renderApp('/w/default/apps/support-chat/access');
    await screen.findByRole('list', { name: 'Embed tokens' });
    await user.click(screen.getByRole('button', { name: 'Make an embed token' }));
    const form = await screen.findByRole('dialog', { name: 'Make an embed token' });
    await user.type(within(form).getByRole('textbox', { name: /^Name/ }), 'Partner portal');
    await user.type(within(form).getByRole('textbox', { name: /Sites that may embed it/ }), 'https://partners.example.com');
    await user.click(within(form).getByRole('button', { name: 'Make' }));
    const secret = await screen.findByRole('alertdialog', { name: 'Your new embed token' });
    const value = (within(secret).getByRole('textbox') as HTMLInputElement).value;
    const code = await within(within(secret).getByRole('group', { name: 'Chat button for your site' })).findByRole('region', { name: 'Code, html' });
    expect(code).toHaveTextContent(`data-token="${value}"`);
    expect(within(secret).getByText(/It carries the new token, so copy it now\./)).toBeInTheDocument();
    await user.click(within(secret).getByRole('checkbox'));
    await user.click(within(secret).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(document.body.textContent).not.toContain(value);
    expect(screen.getByRole('group', { name: 'Chat button for your site' })).toHaveTextContent(`data-token="${tokenPlaceholder}"`);
  });

  it('says so when the launcher\'s hash cannot be read, and reads it again on asking', async () => {
    server.use(http.get(`${testOrigin}/api/v1/public/launcher`, () => problem('studio.internal', 'Boom.', 500), { once: true }));
    const { user } = renderApp('/w/default/apps/support-chat/access');
    const group = await screen.findByRole('group', { name: 'Chat button for your site' });
    await user.click(await within(group).findByRole('button', { name: 'Try again' }));
    expect(await within(group).findByRole('region', { name: 'Code, html' })).toHaveTextContent('launcher.js');
  });

  it('offers no launcher for an app that is not a chat', async () => {
    renderApp('/w/default/apps/triage-api/access');
    expect(await screen.findByRole('list', { name: 'Keys' })).toBeInTheDocument();
    expect(screen.queryByRole('group', { name: 'Chat button for your site' })).not.toBeInTheDocument();
  });
});
