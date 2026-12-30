// A skill's page (design 12, section 6.9): opened from the list; its versions, a version's files and the chosen file; the difference between two
// versions; a file edited into a new version; a version deleted after a confirmation; the skill refused while a design version pins it; a
// builder reads it and changes nothing; a skill that does not exist says so.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';
import { isTextFile } from './SkillPage';

const asRole = (role: string) => server.use(http.get(`${testOrigin}/api/v1/me`, () => HttpResponse.json({
  ...db.list('me')[0], workspaces: [{ id: 'wsp_default', slug: 'default', name: 'Customer care', role }],
})));

describe('SkillPage', () => {
  it('shows text files and no other', () => {
    expect(isTextFile('text/markdown')).toBe(true);
    expect(isTextFile('application/yaml')).toBe(true);
    expect(isTextFile('application/pdf')).toBe(false);
  });

  it('opens from the list with its versions, a version\'s files, a file and the difference', async () => {
    const { user, router } = renderApp('/w/default/catalogue/skills');
    await user.click(await screen.findByRole('link', { name: 'House tone' }));
    const overview = await screen.findByRole('region', { name: 'House tone' });
    // Each region can show before its content has loaded when the whole suite runs at once, so the content is waited for.
    await waitFor(() => expect(overview).toHaveTextContent('Writes to customers in the house tone.'));
    const versions = await screen.findByRole('list', { name: 'Versions' });
    await waitFor(() => expect(within(versions).getAllByRole('listitem')).toHaveLength(2));
    const files = await screen.findByRole('region', { name: 'Files of version 2' });
    await waitFor(() => expect(files).toHaveTextContent('Proprietary'));
    await user.click(await within(files).findByRole('button', { name: 'SKILL.md' }));
    const file = await screen.findByRole('region', { name: 'File SKILL.md' });
    expect(await within(file).findByText(/Write warmly and briefly/)).toBeInTheDocument();
    // The address follows the file a moment later under load: wait for it.
    await waitFor(() => expect(router.state.location.search).toContain('file=SKILL.md'));
    const difference = await screen.findByRole('region', { name: 'Difference' });
    const changes = await within(difference).findByRole('list', { name: 'What changed from version 1 to 2' });
    await waitFor(() => expect(changes).toHaveTextContent('added examples/apology.md'));
    expect(changes).toHaveTextContent('changed SKILL.md');
    await user.click(await within(versions).findByRole('button', { name: 'Version 1' }));
    const first = await screen.findByRole('region', { name: 'Files of version 1' });
    await waitFor(() => expect(within(first).queryByRole('button', { name: 'apology.md' })).not.toBeInTheDocument());
    expect(await within(first).findByRole('button', { name: 'refund.md' })).toBeInTheDocument();
  });

  it('saves an edited file as a new version', async () => {
    const sent: unknown[] = [];
    server.use(http.post(/\/skills\/house-tone\/versions$/, async ({ request }) => { sent.push(await request.clone().json()); }));
    const { user, router } = renderApp('/w/default/catalogue/skills/house-tone?file=examples%2Frefund.md');
    const file = await screen.findByRole('region', { name: 'File examples/refund.md' });
    await within(file).findByText(/Your refund is on its way/);
    await user.click(within(file).getByRole('button', { name: 'Edit' }));
    const text = within(file).getByRole('textbox', { name: 'Text of examples/refund.md' });
    await user.clear(text);
    await user.type(text, 'Your refund is on its way, with our thanks.');
    await user.click(within(file).getByRole('button', { name: 'Save as a new version' }));
    await waitFor(() => expect(db.list('skillVersions').filter((v) => v.skill === 'skl_tone')).toHaveLength(3));
    expect(sent).toEqual([{ basedOn: 2, files: [{ path: 'examples/refund.md', text: 'Your refund is on its way, with our thanks.' }] }]);
    await waitFor(() => expect(router.state.location.search).toContain('version=3'));
    expect(await screen.findByRole('region', { name: 'Files of version 3' })).toBeInTheDocument();
  });

  it('deletes a version after a confirmation, and refuses the skill while a design version pins it', async () => {
    const { user } = renderApp('/w/default/catalogue/skills/house-tone');
    const versions = await screen.findByRole('list', { name: 'Versions' });
    await user.click(within(versions).getByRole('button', { name: 'Delete version 1' }));
    let confirm = await screen.findByRole('alertdialog', { name: 'Delete version 1 of House tone?' });
    await user.click(within(confirm).getByRole('button', { name: 'Delete version' }));
    await waitFor(() => expect(db.find('skillVersions', 'sv_1')).toBeUndefined());
    await waitFor(() => expect(within(screen.getByRole('list', { name: 'Versions' })).getAllByRole('listitem')).toHaveLength(1));
    await user.click(screen.getByRole('button', { name: 'Delete skill' }));
    confirm = await screen.findByRole('alertdialog', { name: 'Delete House tone?' });
    expect(confirm).toHaveTextContent('Every version is deleted.');
    await user.click(within(confirm).getByRole('button', { name: 'Delete skill' }));
    expect(await within(confirm).findByText('Pinned by support/refund-agent@3, which are live or the latest. Change those first.')).toBeInTheDocument();
    expect(db.find('skills', 'skl_tone')).toBeDefined();
  });

  it('lets a builder read a skill and its files but not change them', async () => {
    asRole('builder');
    renderApp('/w/default/catalogue/skills/house-tone?file=SKILL.md');
    const file = await screen.findByRole('region', { name: 'File SKILL.md' });
    await within(file).findByText(/Write warmly and briefly/);
    expect(within(file).queryByRole('button', { name: 'Edit' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete skill' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete version 1' })).not.toBeInTheDocument();
  });

  it('says so when the skill does not exist', async () => {
    renderApp('/w/default/catalogue/skills/no-such-skill');
    expect(await screen.findByText('This doesn\'t exist, or you can\'t see it.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'All skills' })).toBeInTheDocument();
  });
});
