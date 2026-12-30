// The workspace's own templates in the gallery (STU-EXT-3; T12.2): a solution saved as a template by an administrator, a name the gallery has
// already refused, and the workspace's templates removed from Home and from From template; a builder neither saves nor removes them.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { emptyDocument } from '@/mocks/seed';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';

function asRole(role: string) {
  const me = db.list('me')[0]!;
  db.update('me', me.id, { workspaces: (me.workspaces as { slug: string }[]).map((w) => (w.slug === 'default' ? { ...w, role } : w)) });
}

const ownTemplate = () => db.insert('gallery', {
  id: 'returns-desk', name: 'Returns desk', kind: 'agent', description: 'Our own agent for returns.', document: emptyDocument('agent'), category: 'support', source: 'workspace',
});

describe('Save as template', () => {
  it('adds the solution to the workspace\'s gallery, and refuses a name the gallery has already', async () => {
    const { user } = renderApp('/w/default/solutions/support');
    await user.click(await screen.findByRole('button', { name: 'More actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Save as template' }));
    const dialog = await screen.findByRole('dialog', { name: 'Save Support assistant as a template' });
    await user.type(within(dialog).getByRole('textbox', { name: /Category/ }), 'support');
    await user.click(within(dialog).getByRole('button', { name: 'Save as template' }));
    expect(await screen.findByText('Saved Support assistant as a template')).toBeInTheDocument();
    expect(db.find('gallery', 'support-assistant')).toMatchObject({ name: 'Support assistant', source: 'workspace', category: 'support' });

    await user.click(screen.getByRole('button', { name: 'More actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Save as template' }));
    const again = await screen.findByRole('dialog', { name: 'Save Support assistant as a template' });
    await user.click(within(again).getByRole('button', { name: 'Save as template' }));
    expect(await within(again).findByText("The gallery has a template 'support-assistant' already.")).toBeInTheDocument();
  });

  it('is not offered to a builder', async () => {
    asRole('builder');
    const { user } = renderApp('/w/default/solutions/support');
    await user.click(await screen.findByRole('button', { name: 'More actions' }));
    expect(await screen.findByRole('menuitem', { name: 'Export' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: 'Save as template' })).not.toBeInTheDocument();
  });
});

describe('The workspace\'s own templates', () => {
  it('are marked on Home and removed after a confirmation; the deployment\'s are not', async () => {
    ownTemplate();
    const { user } = renderApp('/w/default');
    const gallery = await screen.findByRole('list', { name: 'Start from a template' });
    const card = within(gallery).getByText('Returns desk').closest('li')!;
    expect(card).toHaveTextContent("This workspace's");
    expect(within(gallery).getAllByRole('button', { name: /^Remove the/ })).toHaveLength(1);
    await user.click(within(card).getByRole('button', { name: 'Remove the Returns desk template' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Remove the Returns desk template?' });
    await user.click(within(dialog).getByRole('button', { name: 'Remove template' }));
    await waitFor(() => expect(within(screen.getByRole('list', { name: 'Start from a template' })).queryByText('Returns desk')).not.toBeInTheDocument());
    expect(db.find('gallery', 'returns-desk')).toBeUndefined();
  });

  it('says why when the server refuses to remove one', async () => {
    ownTemplate();
    server.use(http.delete(/\/gallery\/returns-desk$/, () => HttpResponse.json(
      { type: 'about:blank', title: 'Forbidden', status: 403, code: 'studio.auth.forbidden', detail: 'Only an administrator.' }, { status: 403, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = renderApp('/w/default');
    await user.click(await screen.findByRole('button', { name: 'Remove the Returns desk template' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Remove the Returns desk template?' });
    await user.click(within(dialog).getByRole('button', { name: 'Remove template' }));
    expect(await within(dialog).findByText("You don't have permission to do this.")).toBeInTheDocument();
    expect(db.find('gallery', 'returns-desk')).toBeDefined();
  });

  it('are removed from From template too', async () => {
    ownTemplate();
    const { user } = renderApp('/w/default/solutions');
    await user.click((await screen.findAllByRole('button', { name: 'From template' }))[0]!);
    const dialog = await screen.findByRole('dialog', { name: /template/i });
    const own = await within(dialog).findByRole('list', { name: "This workspace's templates" });
    await user.click(within(own).getByRole('button', { name: 'Remove the Returns desk template' }));
    await user.click(within(await screen.findByRole('alertdialog', { name: 'Remove the Returns desk template?' })).getByRole('button', { name: 'Remove template' }));
    await waitFor(() => expect(within(dialog).queryByRole('radio', { name: /^Returns desk/ })).not.toBeInTheDocument());
  });

  it('are not removed by a builder', async () => {
    ownTemplate();
    asRole('builder');
    renderApp('/w/default');
    const gallery = await screen.findByRole('list', { name: 'Start from a template' });
    await within(gallery).findByText('Returns desk');
    expect(within(gallery).queryByRole('button', { name: /^Remove the/ })).not.toBeInTheDocument();
    expect(within(gallery).getByRole('button', { name: 'Use the Returns desk template' })).toBeInTheDocument();
  });
});
