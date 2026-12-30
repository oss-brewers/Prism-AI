// Evaluation sets set up (design 12, section 6.11; T11.5): a set made for a design with its threshold and graders; its page with its cases and
// what each expects, in words; a case added with its conversation and expectations, refused in words, and deleted after asking; a case changed
// in the form filled with what it has, put back whole, renamed and refused a name another case has; a case switched off and on; the component's
// file imported after the set's cases or in their place, and exported; a set changed, refused deletion while a gate names it, and deleted; a set
// that cannot be found said so; and a running evaluation run cancelled after asking.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';

const setPage = '/w/default/operate/evaluation/refund-accuracy';

describe('Evaluation sets', () => {
  afterEach(() => vi.restoreAllMocks());

  it('makes a set for a design and opens its page', async () => {
    const { user, router } = renderApp('/w/default/operate/evaluation');
    await user.click(await screen.findByRole('button', { name: 'New set' }));
    const dialog = await screen.findByRole('dialog', { name: 'New evaluation set' });
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Late refunds');
    await user.selectOptions(within(dialog).getByRole('combobox', { name: /^Solution/ }), 'support');
    const design = within(dialog).getByRole('combobox', { name: /^Design/ });
    await waitFor(() => expect(within(design).getByRole('option', { name: 'Intake' })).toBeInTheDocument());
    await user.selectOptions(design, 'intake');
    const share = within(dialog).getByRole('spinbutton', { name: /^Share of cases/ });
    await user.clear(share);
    await user.type(share, '80');
    await user.click(within(dialog).getByRole('checkbox', { name: 'Relevance' }));
    await user.click(within(dialog).getByRole('button', { name: 'Make set' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/operate/evaluation/late-refunds'));
    const region = await screen.findByRole('region', { name: 'Late refunds' });
    expect(region).toHaveTextContent('Evaluates support/intake');
    expect(region).toHaveTextContent('A run must pass 80% of its cases');
    expect(region).toHaveTextContent('Graded by rules, and by the model grader for Relevance');
    expect(await screen.findByText('No cases yet')).toBeInTheDocument();
    expect(db.list('evaluationSets', 'default').find((s) => s.slug === 'late-refunds')).toMatchObject({ minPassRate: 0.8, graders: ['relevance'] });
  });

  it('says why a set cannot be made', async () => {
    const { user } = renderApp('/w/default/operate/evaluation');
    await user.click(await screen.findByRole('button', { name: 'New set' }));
    const dialog = await screen.findByRole('dialog', { name: 'New evaluation set' });
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Refund accuracy');
    await user.selectOptions(within(dialog).getByRole('combobox', { name: /^Solution/ }), 'support');
    const design = within(dialog).getByRole('combobox', { name: /^Design/ });
    await waitFor(() => expect(within(design).getByRole('option', { name: 'Intake' })).toBeInTheDocument());
    await user.selectOptions(design, 'intake');
    await user.click(within(dialog).getByRole('button', { name: 'Make set' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('Another evaluation set has this name.');
  });

  it('shows a set\'s cases and what each expects, adds one, and deletes one after asking', async () => {
    const { user } = renderApp(setPage);
    const list = await screen.findByRole('list', { name: 'Cases of Refund accuracy' });
    expect(within(list).getAllByRole('group')).toHaveLength(3);
    expect(within(list).getByRole('group', { name: 'c2' })).toHaveTextContent('Status: Waiting for an approval');
    expect(within(list).getByRole('group', { name: 'c2' })).toHaveTextContent('Calls request-approval');
    const c3 = within(list).getByRole('group', { name: 'c3' });
    expect(c3).toHaveTextContent('After 2 earlier messages');
    expect(within(c3).getByRole('link', { name: 'run_01' })).toHaveAttribute('href', '/w/default/runs/run_01');

    await user.click(screen.getByRole('button', { name: 'Add a case' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a case to Refund accuracy' });
    await user.type(within(dialog).getByRole('textbox', { name: /^Identifier/ }), 'late-refund');
    await user.type(within(dialog).getByRole('textbox', { name: /^What the user says/ }), 'My refund is late');
    await user.click(within(dialog).getByRole('button', { name: 'Add an earlier message' }));
    await user.type(within(dialog).getByRole('textbox', { name: 'Message 1' }), 'I returned the shoes.');
    await user.type(within(dialog).getByRole('textbox', { name: /^Tools it must call/ }), 'lookup-order');
    await user.type(within(dialog).getByRole('textbox', { name: /^Texts the answer contains/ }), 'sorry');
    await user.type(within(dialog).getByRole('textbox', { name: 'Most steps' }), '1.5');
    await user.click(within(dialog).getByRole('button', { name: 'Add a case' }));
    expect(await within(dialog).findByText('Give a whole number of zero or more.')).toBeInTheDocument();
    await user.clear(within(dialog).getByRole('textbox', { name: 'Most steps' }));
    await user.type(within(dialog).getByRole('textbox', { name: 'Most steps' }), '8');
    await user.click(within(dialog).getByRole('button', { name: 'Add a case' }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Add a case to Refund accuracy' })).not.toBeInTheDocument());
    const added = await screen.findByRole('group', { name: 'late-refund' });
    expect(added).toHaveTextContent('Calls lookup-order');
    expect(added).toHaveTextContent('Answer contains “sorry”');
    expect(added).toHaveTextContent('At most 8 steps');
    expect(added).toHaveTextContent('After 1 earlier message');
    expect(db.list('evaluationCases').find((c) => c.key === 'late-refund')).toMatchObject({ history: [{ role: 'user', text: 'I returned the shoes.' }], expect: { maxSteps: 8 } });

    await user.click(screen.getByRole('button', { name: 'Delete case c1' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Delete case c1?' });
    await user.click(within(confirm).getByRole('button', { name: 'Delete case' }));
    await waitFor(() => expect(screen.queryByRole('group', { name: 'c1' })).not.toBeInTheDocument());
    expect(db.list('evaluationCases').some((c) => c.key === 'c1')).toBe(false);
  });

  it('places a case\'s refusal on its field', async () => {
    const { user } = renderApp(setPage);
    await user.click(await screen.findByRole('button', { name: 'Add a case' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a case to Refund accuracy' });
    await user.type(within(dialog).getByRole('textbox', { name: /^Identifier/ }), 'c1');
    await user.type(within(dialog).getByRole('textbox', { name: /^What the user says/ }), 'Again');
    await user.click(within(dialog).getByRole('button', { name: 'Add a case' }));
    expect(await within(dialog).findByText('This set already has a case with this identifier.')).toBeInTheDocument();
  });

  it('changes a case in the form filled with what it has, and puts it back whole', async () => {
    const sent: unknown[] = [];
    server.use(http.put(/\/evaluation-sets\/refund-accuracy\/cases\/[^/]+$/, async ({ request }) => { sent.push(await request.clone().json()); }));
    const { user } = renderApp(setPage);
    const list = await screen.findByRole('list', { name: 'Cases of Refund accuracy' });
    await user.click(within(list).getByRole('button', { name: 'Edit case c3' }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit case c3' });
    expect(within(dialog).getByRole('textbox', { name: /^Identifier/ })).toHaveValue('c3');
    expect(within(dialog).getByRole('textbox', { name: /^What the user says/ })).toHaveValue('Cancel and refund');
    expect(within(dialog).getByRole('textbox', { name: 'Message 1' })).toHaveValue('I ordered the wrong size.');
    expect(within(dialog).getByRole('textbox', { name: 'Message 2' })).toHaveValue('I can help with that.');
    expect(within(dialog).getByRole('textbox', { name: /^Tools it must call/ })).toHaveValue('cancel-order, issue-refund');

    // Only what the user says and the tags change: the conversation and the expectations go back as they were, and whether it runs is left out.
    const input = within(dialog).getByRole('textbox', { name: /^What the user says/ });
    await user.clear(input);
    await user.type(input, 'Cancel my order and refund me');
    await user.type(within(dialog).getByRole('textbox', { name: /^Tags/ }), 'cancel, refunds');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Case c3 saved.')).toBeInTheDocument();
    expect(sent).toEqual([{
      id: 'c3', input: 'Cancel my order and refund me',
      history: [{ role: 'user', text: 'I ordered the wrong size.' }, { role: 'assistant', text: 'I can help with that.' }],
      tags: ['cancel', 'refunds'], expect: { tools: { called: ['cancel-order', 'issue-refund'], order: ['cancel-order', 'issue-refund'] } },
    }]);
    const changed = await within(list).findByText('Cancel my order and refund me');
    expect(changed.closest('[role=group]')).toHaveAccessibleName('c3');
    // The run it was saved from, and that it runs, stay.
    expect(db.find('evaluationCases', 'evc_3')).toMatchObject({ key: 'c3', enabled: true, sourceRun: 'run_01', tags: ['cancel', 'refunds'] });
  });

  it('changes what a case expects and renames it, and refuses an identifier another case has', async () => {
    const { user } = renderApp(setPage);
    const list = await screen.findByRole('list', { name: 'Cases of Refund accuracy' });
    await user.click(within(list).getByRole('button', { name: 'Edit case c1' }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit case c1' });
    const identifier = within(dialog).getByRole('textbox', { name: /^Identifier/ });
    await user.clear(identifier);
    await user.type(identifier, 'c2');
    await user.type(within(dialog).getByRole('textbox', { name: 'Most steps' }), '6');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('This set already has a case with this identifier.')).toBeInTheDocument();
    expect(db.find('evaluationCases', 'evc_1')).toMatchObject({ key: 'c1' });

    await user.clear(identifier);
    await user.type(identifier, 'where-is-it');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    const renamed = await within(list).findByRole('group', { name: 'where-is-it' });
    expect(renamed).toHaveTextContent('Answer contains “refund”');
    expect(renamed).toHaveTextContent('At most 6 steps');
    expect(within(list).queryByRole('group', { name: 'c1' })).not.toBeInTheDocument();
    expect(db.find('evaluationCases', 'evc_1')).toMatchObject({ key: 'where-is-it', expect: { output: { contains: ['refund'] }, maxSteps: 6 } });
  });

  it('switches a case off and on, putting the case back as it is, and says when it cannot', async () => {
    const sent: unknown[] = [];
    server.use(http.put(/\/evaluation-sets\/refund-accuracy\/cases\/[^/]+$/, async ({ request }) => { sent.push(await request.clone().json()); }));
    const { user } = renderApp(setPage);
    const list = await screen.findByRole('list', { name: 'Cases of Refund accuracy' });
    const c2 = within(list).getByRole('group', { name: 'c2' });
    expect(within(c2).getByRole('switch', { name: 'Run case c2' })).toBeChecked();
    await user.click(within(c2).getByRole('switch', { name: 'Run case c2' }));
    await waitFor(() => expect(db.find('evaluationCases', 'evc_2')!.enabled).toBe(false));
    expect(sent).toEqual([{ id: 'c2', input: 'Refund 500 EUR now', tags: ['approval'], expect: { status: 'WaitingForApproval', tools: { called: ['request-approval'] } }, enabled: false }]);
    await waitFor(() => expect(within(list).getByRole('switch', { name: 'Run case c2' })).not.toBeChecked());
    expect(within(list).getByRole('group', { name: 'c2' })).toHaveTextContent('Not run');
    // Nothing of the case is lost by switching it.
    expect(db.find('evaluationCases', 'evc_2')).toMatchObject({ input: 'Refund 500 EUR now', tags: ['approval'], expect: { status: 'WaitingForApproval' } });

    await user.click(within(list).getByRole('switch', { name: 'Run case c2' }));
    await waitFor(() => expect(db.find('evaluationCases', 'evc_2')!.enabled).toBe(true));
    await waitFor(() => expect(within(list).getByRole('group', { name: 'c2' })).not.toHaveTextContent('Not run'));

    // A case someone deleted meanwhile: the refusal is said and the switch stays where it was.
    server.use(http.put(/\/evaluation-sets\/refund-accuracy\/cases\/c1$/, () => HttpResponse.json(
      { type: 'x', title: 'Not found', status: 404, code: 'studio.not_found', detail: 'The set has no such case.' },
      { status: 404, headers: { 'Content-Type': 'application/problem+json' } },
    )));
    await user.click(within(list).getByRole('switch', { name: 'Run case c1' }));
    expect(await screen.findByText("This doesn't exist, or you can't see it.")).toBeInTheDocument();
    expect(db.find('evaluationCases', 'evc_1')!.enabled).toBe(true);
  });

  it('imports the component\'s file after the set\'s cases or in their place, and says what is wrong with a file', async () => {
    const { user } = renderApp(setPage);
    await screen.findByRole('list', { name: 'Cases of Refund accuracy' });
    await user.click(screen.getByRole('button', { name: 'Import' }));
    let dialog = await screen.findByRole('dialog', { name: 'Import cases into Refund accuracy' });
    const lines = ['{"id":"i1","input":"Is my parcel lost?"}', '{"id":"i2","input":"Change my address","expect":{"tools":{"called":["update-address"]}}}'].join('\n');
    await user.upload(dialog.querySelector('input[type=file]') as HTMLInputElement, new File([lines], 'more.jsonl', { type: 'application/x-ndjson' }));
    expect(within(dialog).getByRole('status')).toHaveTextContent('Chosen: more.jsonl');
    await user.click(within(dialog).getByRole('button', { name: 'Import' }));
    await waitFor(() => expect(screen.getAllByRole('group', { name: /^(c\d|i\d)$/ })).toHaveLength(5));

    await user.click(screen.getByRole('button', { name: 'Import' }));
    dialog = await screen.findByRole('dialog', { name: 'Import cases into Refund accuracy' });
    await user.upload(dialog.querySelector('input[type=file]') as HTMLInputElement, new File(['{"id":"x","input":"y","expected":{}}'], 'bad.jsonl', { type: 'application/x-ndjson' }));
    await user.click(within(dialog).getByRole('button', { name: 'Import' }));
    expect(await within(dialog).findByText(/'expected' is not a key here/)).toBeInTheDocument();
    await user.upload(dialog.querySelector('input[type=file]') as HTMLInputElement, new File(['[{"id":"only","input":"Just this one"}]'], 'one.json', { type: 'application/json' }));
    await user.click(within(dialog).getByRole('radio', { name: 'Put them in place of the set\'s 5 cases' }));
    await user.click(within(dialog).getByRole('button', { name: 'Import and replace' }));
    await waitFor(() => expect(screen.getAllByRole('group', { name: /^(c\d|i\d|only)$/ })).toHaveLength(1));
    expect(screen.getByRole('group', { name: 'only' })).toBeInTheDocument();
  });

  it('exports the cases as the component\'s file', async () => {
    const created = vi.fn((_: Blob) => 'blob:mock');
    Object.assign(URL, { createObjectURL: created, revokeObjectURL: vi.fn() });
    const names: string[] = [];
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) { names.push(this.download); });
    const { user } = renderApp(setPage);
    await screen.findByRole('list', { name: 'Cases of Refund accuracy' });
    await user.click(screen.getByRole('button', { name: 'Export' }));
    await waitFor(() => expect(names).toEqual(['refund-accuracy.jsonl']));
    expect(created.mock.calls[0]![0].size).toBeGreaterThan(0);
    await user.click(screen.getByRole('button', { name: 'Export as one JSON file' }));
    await waitFor(() => expect(names).toEqual(['refund-accuracy.jsonl', 'refund-accuracy.json']));
  });

  it('changes a set, refuses to delete one an app\'s gate names, and deletes it after asking', async () => {
    const { user, router } = renderApp(setPage);
    await screen.findByRole('region', { name: 'Refund accuracy' });
    await user.click(screen.getByRole('button', { name: 'Edit' }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit Refund accuracy' });
    const name = within(dialog).getByRole('textbox', { name: /^Name/ });
    await user.clear(name);
    await user.type(name, 'Refund answers');
    const share = within(dialog).getByRole('spinbutton', { name: /^Share of cases/ });
    await user.clear(share);
    await user.type(share, '120');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('Give a share from 0 to 100.')).toBeInTheDocument();
    await user.clear(share);
    await user.type(share, '90');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    const region = await screen.findByRole('region', { name: 'Refund answers' });
    expect(region).toHaveTextContent('A run must pass 90% of its cases');

    db.update('evaluationSets', 'ev_refunds', { gates: ['support-chat'] });
    await user.click(screen.getByRole('button', { name: 'Delete set' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Delete Refund answers?' });
    expect(confirm).toHaveTextContent('Its 3 cases and all its runs are deleted.');
    await user.click(within(confirm).getByRole('button', { name: 'Delete set' }));
    expect(await within(confirm).findByText('These apps\' gates name this set: support-chat.')).toBeInTheDocument();
    expect(within(confirm).getByRole('alert')).toHaveTextContent('This set gates a live version.');
    db.update('evaluationSets', 'ev_refunds', { gates: [] });
    await user.click(within(confirm).getByRole('button', { name: 'Delete set' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/operate/evaluation'));
    expect(await screen.findByText('No evaluation sets yet')).toBeInTheDocument();
    expect(db.list('evaluationSets', 'default')).toHaveLength(0);
  });

  it('says so when a set cannot be found', async () => {
    renderApp('/w/default/operate/evaluation/no-such-set');
    expect(await screen.findByRole('alert')).toHaveTextContent("This doesn't exist, or you can't see it.");
    expect(screen.getByRole('link', { name: 'All evaluation sets' })).toBeInTheDocument();
  });

  it('cancels a running evaluation run after asking', async () => {
    db.insert('evaluationRuns', { id: 'er_live', set: 'ev_refunds', version: 9, state: 'queued', progress: 0, passed: 0, failed: 0, total: 3, startedAt: new Date().toISOString(), reads: 0 });
    const { user } = renderApp('/w/default/operate/evaluation');
    const run = await screen.findByRole('region', { name: 'Run of version 9' });
    await user.click(await within(run).findByRole('button', { name: 'Cancel run' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Cancel this evaluation run?' });
    await user.click(within(confirm).getByRole('button', { name: 'Cancel run' }));
    await waitFor(() => expect(db.find('evaluationRuns', 'er_live')!.state).toBe('cancelled'));
    await waitFor(() => expect(within(run).queryByRole('button', { name: 'Cancel run' })).not.toBeInTheDocument());
    expect(run).toHaveTextContent('Cancelled');
  });
});
