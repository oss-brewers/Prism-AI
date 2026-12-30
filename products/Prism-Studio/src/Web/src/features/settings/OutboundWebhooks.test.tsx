// The workspace's outbound webhooks against the mock server (design 08, section 2.5): each with the events it takes and its deliveries; one
// made with its signing secret shown once, refused on its address first.
import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';

describe('Outbound webhooks', () => {
  it('lists each webhook with the events it takes and its deliveries', async () => {
    const { user } = renderApp('/w/default/settings/webhooks');
    const item = await screen.findByRole('group', { name: 'https://hooks.example.com/studio' });
    expect(item).toHaveTextContent('Takes: A run fails, An app\'s live version changes');
    await user.click(within(item).getByRole('button', { name: 'Show deliveries' }));
    const table = await within(item).findByRole('table', { name: 'Deliveries to https://hooks.example.com/studio' });
    expect(table).toHaveTextContent(/Delivered/);
    expect(table).toHaveTextContent(/2 attempts so far, next/);
  });

  it('makes a webhook, placing a refusal on its address, and shows its signing secret once', async () => {
    const { user } = renderApp('/w/default/settings/webhooks');
    await user.click(await screen.findByRole('button', { name: 'New outbound webhook' }));
    const dialog = await screen.findByRole('dialog', { name: 'New outbound webhook' });
    const url = within(dialog).getByRole('textbox', { name: /^Address/ });
    await user.type(url, 'http://plain.example.com');
    await user.click(within(dialog).getByRole('checkbox', { name: 'A design is published' }));
    await user.click(within(dialog).getByRole('button', { name: 'Make webhook' }));
    expect(await within(dialog).findByText('The address is an https address.')).toBeInTheDocument();
    await user.clear(url);
    await user.type(url, 'https://ci.example.com/hook');
    await user.click(within(dialog).getByRole('button', { name: 'Make webhook' }));
    const secret = await screen.findByRole('alertdialog', { name: 'The webhook\'s signing secret' });
    const value = (within(secret).getByRole('textbox') as HTMLInputElement).value;
    expect(value).toMatch(/^whsec_/);
    await user.click(within(secret).getByRole('checkbox'));
    await user.click(within(secret).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(document.body.textContent).not.toContain(value);
    expect(await screen.findByRole('group', { name: 'https://ci.example.com/hook' })).toHaveTextContent('Takes: A design is published');
    expect(db.list('webhookSubscriptions').find((s) => s.url === 'https://ci.example.com/hook')).toMatchObject({ events: ['studio.design.published'], enabled: true });
  });
});
