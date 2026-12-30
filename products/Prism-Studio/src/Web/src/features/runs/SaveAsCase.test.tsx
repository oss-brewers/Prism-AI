// "Save as a case" on a run's page (design 09, section 1.4; T11.5): the run becomes a case of a set of its design, with its input given where
// Studio did not keep it and, after the builder's correction, what is expected; a run whose design no set tests says so; a viewer is not offered it.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

describe('Save as a case', () => {
  it('saves a run as a case of its design\'s set, with its input and a corrected expectation', async () => {
    const { user } = renderApp('/w/default/runs/run_01');
    await user.click(await screen.findByRole('button', { name: 'Save as a case' }));
    const dialog = await screen.findByRole('dialog', { name: 'Save run run_01 as a case' });
    expect(await within(dialog).findByRole('combobox', { name: /^Set/ })).toHaveValue('refund-accuracy');
    await user.click(within(dialog).getByRole('button', { name: 'Save as a case' }));
    expect(await within(dialog).findByText("Studio does not keep this run's input: give it as input.")).toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: /^What the user says/ }), 'Where is my parcel?');
    await user.type(within(dialog).getByRole('textbox', { name: /^Tags/ }), 'parcels, saved');
    await user.click(within(dialog).getByRole('radio', { name: 'Something else: correct it' }));
    await user.click(within(dialog).getByRole('checkbox', { name: 'The answer cites at least one source' }));
    await user.click(within(dialog).getByRole('button', { name: 'Save as a case' }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Save run run_01 as a case' })).not.toBeInTheDocument());
    expect(await screen.findByText('Saved as a case of Refund accuracy.')).toBeInTheDocument();
    expect(db.list('evaluationCases').find((c) => c.key === 'run-run_01')).toMatchObject({
      input: 'Where is my parcel?', tags: ['parcels', 'saved'], expect: { citations: { required: true } }, sourceRun: 'run_01',
    });
  });

  it('says so when no set tests the run\'s design', async () => {
    const { user } = renderApp('/w/default/runs/run_02');
    await user.click(await screen.findByRole('button', { name: 'Save as a case' }));
    const dialog = await screen.findByRole('dialog', { name: 'Save run run_02 as a case' });
    expect(await within(dialog).findByText(/No evaluation set tests triage-agent yet\./)).toBeInTheDocument();
    expect(within(dialog).getByRole('link', { name: 'Make one in Operate' })).toHaveAttribute('href', '/w/default/operate/evaluation');
    expect(within(dialog).getByRole('button', { name: 'Save as a case' })).toBeDisabled();
  });

  it('is not offered to a viewer', async () => {
    server.use(http.get(`${testOrigin}/api/v1/me`, () => HttpResponse.json({ ...db.list('me')[0], workspaces: [{ id: 'w', slug: 'default', name: 'Customer care', role: 'viewer' }] })));
    renderApp('/w/default/runs/run_02');
    expect(await screen.findByRole('list', { name: 'Timeline' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save as a case' })).not.toBeInTheDocument();
  });
});
