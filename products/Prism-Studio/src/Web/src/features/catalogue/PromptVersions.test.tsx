// A prompt's versions (design 12, section 6.9): the latest shown first, another read with who saved it and its findings, and its text taken
// back into the editor, where it is saved as a new version like any other; a version that cannot be read says so.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';

describe('PromptVersions', () => {
  it('reads an earlier version and takes its text back into the editor', async () => {
    const { user } = renderApp('/w/default/catalogue/prompts');
    const card = await screen.findByRole('region', { name: 'Greeting' });
    const versions = within(card).getByRole('region', { name: 'Versions' });
    expect(await within(versions).findByLabelText('Text of version 2')).toHaveTextContent('Hello {{name}}, how can I help with your order today?');
    expect(versions).toHaveTextContent('Version 2, by Dana Ilić');
    expect(within(versions).queryByRole('button', { name: 'Use this text' })).not.toBeInTheDocument();
    await user.selectOptions(within(versions).getByRole('combobox', { name: 'Show version' }), '1');
    expect(await within(versions).findByLabelText('Text of version 1')).toHaveTextContent('Hello, how can I help?');
    await user.click(within(versions).getByRole('button', { name: 'Use this text' }));
    expect(within(card).getByRole('textbox', { name: 'Text' })).toHaveValue('Hello, how can I help?');
    expect(within(card).getByRole('button', { name: 'Save as a new version' })).toBeEnabled();
  });

  it('shows a version\'s findings', async () => {
    server.use(http.get(/\/prompts\/greeting\/versions\/2$/, () => HttpResponse.json({
      number: 2, text: 'Hello {{name}}', variables: ['name', 'order'], createdBy: 'Dana Ilić', createdAt: new Date().toISOString(),
      findings: [{ code: 'prompt.variable_unused', severity: 'Warning', nodeId: null, pointer: '/variables', messageKey: 'prompt.variable_unused', arguments: { variable: 'order' } }],
    })));
    renderApp('/w/default/catalogue/prompts');
    const findings = await screen.findByRole('list', { name: 'Findings' });
    expect(findings).toHaveTextContent('order is declared but the text doesn\'t use it.');
  });

  it('says so when a version cannot be read', async () => {
    server.use(http.get(/\/prompts\/greeting\/versions\/2$/, () => HttpResponse.json(
      { type: 'x', title: 'Gone', status: 404, code: 'studio.not_found', detail: 'There is no such version.' },
      { status: 404, headers: { 'Content-Type': 'application/problem+json' } },
    )));
    renderApp('/w/default/catalogue/prompts');
    const versions = await screen.findByRole('region', { name: 'Versions' });
    await waitFor(() => expect(within(versions).getByRole('alert')).toHaveTextContent('This doesn\'t exist, or you can\'t see it.'));
  });
});
