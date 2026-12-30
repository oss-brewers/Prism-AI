// The workspace as a package against the mock server (T12.1): exported as one file; imported with what the package names mapped to what the
// workspace has, the result listing what was made; refused when a solution is here already, when the deployment lacks what the package needs,
// and to a member who is no administrator.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

const design = (slug: string, name: string) => ({ slug, name, kind: 'agent', draftRevision: 1, document: { schemaVersion: '2.0', kind: 'agent', settings: {}, variables: {}, nodes: [], edges: [], layout: {} } });

function packageFile(content: Record<string, unknown> = {}) {
  return new File([JSON.stringify({
    format: 'prism-workspace', version: 1, workspace: 'elsewhere',
    solutions: [
      { slug: 'returns', name: 'Returns', description: 'Handles returns.', designs: [design('returns-agent', 'Returns agent'), design('returns-team', 'Returns team')] },
      { slug: 'billing', name: 'Billing', designs: [design('billing-agent', 'Billing agent')] },
    ],
    requires: { models: ['route:support'], credentials: ['crm-api', 'erp-key'] },
    ...content,
  })], 'elsewhere.prism-workspace.zip', { type: 'application/zip' });
}

async function openImport(user: ReturnType<typeof renderApp>['user'], file: File) {
  const region = await screen.findByRole('region', { name: 'The workspace as a package' });
  await user.click(within(region).getByRole('button', { name: 'Import a package' }));
  const dialog = await screen.findByRole('dialog', { name: "Import a workspace's package" });
  await user.upload(dialog.querySelector('input[type=file]') as HTMLInputElement, file);
  expect(within(dialog).getByRole('status')).toHaveTextContent(`Ready to import ${file.name}`);
  return { region, dialog };
}

describe('The workspace as a package', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    Reflect.deleteProperty(URL, 'createObjectURL');
    Reflect.deleteProperty(URL, 'revokeObjectURL');
  });

  it('exports the workspace as one file', async () => {
    const saved: { name: string; size: number }[] = [];
    // jsdom has no object addresses: one is given, so that the file reaches the link that saves it.
    URL.createObjectURL = vi.fn((blob: Blob) => { saved.push({ name: '', size: blob.size }); return 'blob:package'; });
    URL.revokeObjectURL = vi.fn();
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function click(this: HTMLAnchorElement) { saved[saved.length - 1]!.name = this.download; });
    const { user } = renderApp('/w/default/settings/workspace');
    const region = await screen.findByRole('region', { name: 'The workspace as a package' });
    await user.click(within(region).getByRole('button', { name: 'Export the workspace' }));
    expect(await screen.findByText('Exported default.prism-workspace.zip')).toBeInTheDocument();
    expect(click).toHaveBeenCalledTimes(1);
    expect(saved[0]!.name).toBe('default.prism-workspace.zip');
    expect(saved[0]!.size).toBeGreaterThan(100);
  });

  it('imports a package, mapping the model and the credential the workspace lacks, and lists what was made', async () => {
    const sent: { mapping?: unknown }[] = [];
    server.events.on('request:start', ({ request }) => { if (request.url.endsWith('/package:import')) void request.clone().json().then((b) => sent.push(b as { mapping?: unknown })); });
    const { user } = renderApp('/w/default/settings/workspace');
    const { region, dialog } = await openImport(user, packageFile());
    await user.click(within(dialog).getByRole('button', { name: 'Import' }));

    // The workspace has crm-api; it lacks the model route and erp-key, which are mapped.
    const mapping = await within(dialog).findByRole('group', { name: 'What the package needs' });
    const model = within(mapping).getByRole('combobox', { name: /^Model route:support/ });
    const credential = within(mapping).getByRole('combobox', { name: /^Credential or secret erp-key/ });
    expect(within(mapping).queryByRole('combobox', { name: /crm-api/ })).not.toBeInTheDocument();
    const again = within(dialog).getByRole('button', { name: 'Import with this mapping' });
    expect(again).toBeDisabled();
    await within(model).findByRole('option', { name: 'GPT-5' });
    await user.selectOptions(model, 'GPT-5');
    await within(credential).findByRole('option', { name: 'billing-basic' });
    await user.selectOptions(credential, 'billing-basic');
    expect(again).toBeEnabled();
    await user.click(again);

    await waitFor(() => expect(screen.queryByRole('dialog', { name: "Import a workspace's package" })).not.toBeInTheDocument());
    server.events.removeAllListeners();
    expect(sent.map((b) => b.mapping)).toEqual([undefined, { models: { 'route:support': 'openai/gpt-5' }, credentials: { 'erp-key': 'billing-basic' } }]);
    const result = await within(region).findByRole('status');
    expect(result).toHaveTextContent('Imported elsewhere.prism-workspace.zip');
    expect(result).toHaveTextContent('It made 2 solutions with 3 designs, each a draft to publish under this workspace\'s policy.');
    expect(result).toHaveTextContent('It added no catalogue item.');
    expect(result).toHaveTextContent('It kept 2 the workspace had already: credential:crm-api, credential:billing-basic');
    const made = within(result).getByRole('list', { name: 'The solutions made' });
    expect(within(made).getByRole('link', { name: 'returns' })).toHaveAttribute('href', '/w/default/solutions/returns');
    expect(made).toHaveTextContent('2 designs');
    expect(db.find('solutions', 'billing', 'default')).toMatchObject({ name: 'Billing', designs: 1 });
    expect(db.list('designs', 'default').filter((d) => d.slug === 'returns-team')).toHaveLength(1);
    await user.click(within(result).getByRole('button', { name: 'Dismiss' }));
    expect(within(region).queryByRole('status')).not.toBeInTheDocument();
  });

  it('says which solution is here already, and makes nothing', async () => {
    const { user } = renderApp('/w/default/settings/workspace');
    const { dialog } = await openImport(user, packageFile({ solutions: [{ slug: 'support', name: 'Support assistant', designs: [] }], requires: {} }));
    await user.click(within(dialog).getByRole('button', { name: 'Import' }));
    expect(await within(dialog).findByText("The workspace has a solution 'support' already.")).toBeInTheDocument();
    expect(dialog).toHaveTextContent('A solution of the package is here already');
    expect(db.list('solutions', 'default')).toHaveLength(3);
  });

  it('says what the deployment does not offer, which no mapping answers', async () => {
    const { user } = renderApp('/w/default/settings/workspace');
    const { dialog } = await openImport(user, packageFile({ requires: { capabilities: ['voice'] } }));
    await user.click(within(dialog).getByRole('button', { name: 'Import' }));
    const alert = await within(dialog).findByRole('alert');
    expect(alert).toHaveTextContent("This deployment doesn't offer what the package needs, and no mapping changes that:");
    expect(alert).toHaveTextContent('The capability voice');
    expect(within(dialog).getByRole('button', { name: 'Import with this mapping' })).toBeDisabled();
  });

  it('says so when the file is no package', async () => {
    const { user } = renderApp('/w/default/settings/workspace');
    const { dialog } = await openImport(user, new File(['{"hello":1}'], 'other.json', { type: 'application/json' }));
    await user.click(within(dialog).getByRole('button', { name: 'Import' }));
    expect(await within(dialog).findByText("This design can't be read.")).toBeInTheDocument();
  });

  it('says why an export was refused', async () => {
    server.use(http.post(`${testOrigin}/api/v1/workspaces/:ws/package:export`, () => HttpResponse.json(
      { code: 'studio.auth.forbidden', title: 'Forbidden', status: 403, detail: 'Only an administrator or the owner exports or imports the whole workspace.' },
      { status: 403, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = renderApp('/w/default/settings/workspace');
    const region = await screen.findByRole('region', { name: 'The workspace as a package' });
    await user.click(within(region).getByRole('button', { name: 'Export the workspace' }));
    expect(await within(region).findByRole('alert')).toHaveTextContent("You don't have permission to do this.");
  });
});
