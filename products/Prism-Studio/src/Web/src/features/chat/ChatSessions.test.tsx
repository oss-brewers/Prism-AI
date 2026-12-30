// A person's conversations in an app's chat (design 12, section 6.6): renamed, pinned and deleted from the list, deletion asked first and
// the open conversation left for a new one; a refusal said in words.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';

async function conversation(name: RegExp) {
  const list = await screen.findByRole('navigation', { name: 'Conversations' });
  const button = await within(list).findByRole('button', { name });
  return button.closest('li')!;
}

describe('Chat sessions', () => {
  it('renames a conversation and pins it', async () => {
    const { user } = renderApp('/w/default/apps/support-chat/chat');
    let item = await conversation(/Change of address/);
    await user.click(within(item).getByRole('button', { name: 'Conversation actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Rename' }));
    const dialog = await screen.findByRole('dialog', { name: 'Rename the conversation' });
    const title = within(dialog).getByRole('textbox', { name: /^Title/ });
    await user.clear(title);
    await user.type(title, 'New delivery address');
    await user.click(within(dialog).getByRole('button', { name: 'Rename' }));
    await waitFor(() => expect(db.find('sessions', 'ses_2')!.title).toBe('New delivery address'));
    item = await conversation(/New delivery address/);

    await user.click(within(item).getByRole('button', { name: 'Conversation actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Pin' }));
    await waitFor(() => expect(db.find('sessions', 'ses_2')!.pinned).toBe(true));
    expect(await conversation(/Pinned/)).toHaveTextContent('New delivery address');
  });

  it('deletes the open conversation after asking, and starts a new one', async () => {
    const { user, router } = renderApp('/w/default/apps/support-chat/chat/ses_2');
    const item = await conversation(/Change of address/);
    await user.click(within(item).getByRole('button', { name: 'Conversation actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Delete' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Delete Change of address?' });
    expect(confirm).toHaveTextContent('its messages and its attachments are deleted');
    await user.click(within(confirm).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/apps/support-chat/chat'));
    expect(db.find('sessions', 'ses_2')).toBeUndefined();
    const list = screen.getByRole('navigation', { name: 'Conversations' });
    await waitFor(() => expect(within(list).queryByRole('button', { name: /Change of address/ })).not.toBeInTheDocument());
  });

  it('says why a deletion was refused and keeps the conversation', async () => {
    server.use(http.delete(/\/sessions\/ses_1$/, () => HttpResponse.json(
      { title: 'No such session.', status: 404, code: 'studio.not_found', retryable: false }, { status: 404, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = renderApp('/w/default/apps/support-chat/chat');
    const item = await conversation(/Where is my refund\?/);
    await user.click(within(item).getByRole('button', { name: 'Conversation actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Delete' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Delete Where is my refund??' });
    await user.click(within(confirm).getByRole('button', { name: 'Delete' }));
    expect(await within(confirm).findByRole('alert')).toBeInTheDocument();
    expect(db.find('sessions', 'ses_1')).toBeDefined();
  });
});
