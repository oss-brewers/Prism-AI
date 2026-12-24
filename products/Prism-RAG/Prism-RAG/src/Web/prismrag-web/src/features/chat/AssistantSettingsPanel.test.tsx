import type { components } from '@prismrag/client';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { beforeEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import { answer, origin, problem, signedIn } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { renderRoutes } from '@/test/render';
import { present } from '@/test/present';
import { server } from '@/test/server';

import { AssistantSettingsPanel, embeddingModelsOf, isVariableKey } from './AssistantSettingsPanel';
import { assistant, assistantAnswer, dataset, modelAnswers } from './chatFixtures';

type Schemas = components['schemas'];

function renderPanel() {
  return renderRoutes(
    [{ path: '/chat/:assistantId/settings', element: <AssistantSettingsPanel /> }],
    '/chat/as1/settings',
  );
}

function datasetsAnswer(items: Schemas['DatasetDto'][]) {
  answer('get', '/api/v1/datasets', { items, nextCursor: null, total: null });
}

async function saved(requests: Request[]): Promise<Schemas['AssistantRequest']> {
  await waitFor(() => {
    expect(requests).toHaveLength(1);
  });
  return (await requests[0]?.clone().json()) as Schemas['AssistantRequest'];
}

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
  signedIn();
  modelAnswers();
  answer('get', '/api/v1/assistants/as1/agentic-template', {
    template: 'You are a research assistant.',
    isDefault: true,
  });
});

describe('AssistantSettingsPanelTests', () => {
  it('fills the values of the preset chosen, and sends values of its own only for manual', async () => {
    assistantAnswer();
    datasetsAnswer([dataset()]);
    const requests = answer('put', '/api/v1/assistants/as1', assistant());
    const { container } = renderPanel();

    const temperature = await screen.findByRole('spinbutton', { name: 'Temperature' });
    expect(temperature).toHaveValue(0.2);
    expect(temperature).toHaveAttribute('readonly');
    await userEvent.click(screen.getByRole('combobox', { name: 'Preset' }));
    await userEvent.click(await screen.findByRole('option', { name: 'Creative' }));

    expect(screen.getByRole('spinbutton', { name: 'Temperature' })).toHaveValue(0.8);
    expect(screen.getByRole('spinbutton', { name: 'Top P' })).toHaveValue(0.9);
    expect(screen.getByRole('spinbutton', { name: 'Presence penalty' })).toHaveValue(0.1);
    expect(await findAccessibilityViolations(container)).toEqual([]);

    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    const creative = await saved(requests);
    expect(creative).toMatchObject({ preset: 'creative', datasets: ['ds1'], features: { citations: true } });
    expect(creative.temperature).toBeUndefined();
    expect(requests[0]?.headers.get('If-Match')).toBe('"v1"');
    expect(await screen.findByText('The settings are saved.')).toBeInTheDocument();
  });

  it('sends the values of a manual preset, and refuses one out of its range', async () => {
    assistantAnswer();
    datasetsAnswer([]);
    const requests = answer('put', '/api/v1/assistants/as1', assistant());
    renderPanel();

    await userEvent.click(await screen.findByRole('combobox', { name: 'Preset' }));
    await userEvent.click(await screen.findByRole('option', { name: 'Manual' }));
    const temperature = screen.getByRole('spinbutton', { name: 'Temperature' });
    await userEvent.clear(temperature);
    await userEvent.type(temperature, '3');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('A value from 0 to 2.')).toBeInTheDocument();
    expect(requests).toHaveLength(0);

    await userEvent.clear(temperature);
    await userEvent.type(temperature, '1.1');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await saved(requests)).toMatchObject({ preset: 'manual', temperature: 1.1, topP: 0.75 });
  });

  it('shows the validation message for datasets of different embedding models, and saves none of them', async () => {
    assistantAnswer(assistant({ datasets: [] }));
    datasetsAnswer([dataset(), dataset({ id: 'ds2', name: 'Contracts', embeddingModel: 'embed@other@scripted' })]);
    const requests = answer('put', '/api/v1/assistants/as1', assistant());
    renderPanel();

    const group = await screen.findByRole('group', { name: 'Datasets' });
    await userEvent.click(await within(group).findByRole('checkbox', { name: /Handbook/ }));
    await userEvent.click(within(group).getByRole('checkbox', { name: /Contracts/ }));

    expect(
      await screen.findByText(
        'The datasets use different embedding models (embed@main@scripted, embed@other@scripted). Choose datasets of one embedding model.',
      ),
    ).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(requests).toHaveLength(0);
  });

  it('says the settings are saved when the version read after the save starts the form again', async () => {
    // The read after the save gives a new version, which replaces the form that saved; the notice must outlive it.
    let version = 1;
    server.use(
      http.get(`${origin}/api/v1/assistants/as1`, () =>
        HttpResponse.json(assistant({ datasets: version === 1 ? [] : ['ds1'] }), {
          headers: { ETag: `"v${String(version)}"` },
        }),
      ),
    );
    datasetsAnswer([dataset()]);
    const requests = answer('put', '/api/v1/assistants/as1', () => {
      version = 2;
      return HttpResponse.json(assistant(), { headers: { ETag: '"v2"' } });
    });
    renderPanel();

    const group = await screen.findByRole('group', { name: 'Datasets' });
    await userEvent.click(await within(group).findByRole('checkbox', { name: /Handbook/ }));
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    expect((await saved(requests)).datasets).toEqual(['ds1']);
    expect(await screen.findByText('The settings are saved.')).toBeInTheDocument();
    await waitFor(() => {
      expect(
        within(screen.getByRole('group', { name: 'Datasets' })).getByRole('checkbox', { name: /Handbook/ }),
      ).toBeChecked();
    });
  });

  it('handles a stale save: says the assistant changed, and reloads it', async () => {
    let version = 1;
    server.use(
      http.get(`${origin}/api/v1/assistants/as1`, () =>
        HttpResponse.json(assistant({ name: version === 1 ? 'HR helper' : 'HR helper (theirs)' }), {
          headers: { ETag: `"v${String(version)}"` },
        }),
      ),
    );
    datasetsAnswer([]);
    answer('put', '/api/v1/assistants/as1', () =>
      problem(412, 'request.stale', 'The assistant changed since you read it. Read it again and repeat the change.'),
    );
    renderPanel();

    await userEvent.click(await screen.findByRole('button', { name: 'Save' }));
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText('The assistant changed')).toBeInTheDocument();

    version = 2;
    await userEvent.click(within(alert).getByRole('button', { name: 'Reload' }));
    // The form read at version 1 stays until the reload's answer comes, so the test waits for the value, not the field.
    await waitFor(() => {
      expect(screen.getByRole('textbox', { name: 'Name' })).toHaveValue('HR helper (theirs)');
    });
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('edits the variables of the system prompt, and refuses a key the API would not take', async () => {
    assistantAnswer(assistant({ variables: [{ key: 'team', optional: false }] }));
    datasetsAnswer([]);
    const requests = answer('put', '/api/v1/assistants/as1', assistant());
    renderPanel();

    const variables = await screen.findByRole('group', { name: 'Variables' });
    await userEvent.click(within(variables).getByRole('button', { name: 'Add a variable' }));
    const keys = within(variables).getAllByRole('textbox', { name: 'Key' });
    await userEvent.type(present(keys[1]), '1bad');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(/A key is a letter or an underscore/)).toBeInTheDocument();

    await userEvent.clear(present(keys[1]));
    await userEvent.type(present(keys[1]), 'region');
    await userEvent.click(present(within(variables).getAllByRole('checkbox', { name: 'Optional' })[1]));
    await userEvent.click(within(variables).getByRole('button', { name: 'Remove team' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect((await saved(requests)).variables).toEqual([{ key: 'region', optional: true }]);
  });

  it('checks an avatar before it is sent, uploads one, and removes it', async () => {
    assistantAnswer(assistant({ hasAvatar: true }));
    datasetsAnswer([]);
    answer(
      'get',
      '/api/v1/assistants/as1/avatar',
      () => new HttpResponse(new Blob([new Uint8Array([0x89, 0x50])]), { headers: { 'Content-Type': 'image/png' } }),
    );
    const uploads = answer('put', '/api/v1/assistants/as1/avatar', assistant({ hasAvatar: true }));
    const removals = answer('delete', '/api/v1/assistants/as1/avatar', assistant({ hasAvatar: false }));
    renderPanel();

    const input = await screen.findByLabelText('Choose an image', { selector: 'input' });
    await userEvent.upload(input, new File(['x'.repeat(10)], 'notes.txt', { type: 'text/plain' }), {
      applyAccept: false,
    });
    expect(await screen.findByText('The image must be a PNG, JPEG or WebP file.')).toBeInTheDocument();
    await userEvent.upload(input, new File([new Uint8Array(4 * 1024 * 1024 + 1)], 'big.png', { type: 'image/png' }));
    expect(await screen.findByText('The image is larger than 4 MB.')).toBeInTheDocument();
    expect(uploads).toHaveLength(0);

    await userEvent.upload(
      input,
      new File([new Uint8Array([0x89, 0x50, 0x4e, 0x47])], 'face.png', { type: 'image/png' }),
    );
    await waitFor(() => {
      expect(uploads).toHaveLength(1);
    });
    expect(uploads[0]?.headers.get('Content-Type')).toBe('image/png');
    expect(new Uint8Array(await present(uploads[0]).arrayBuffer())).toEqual(new Uint8Array([0x89, 0x50, 0x4e, 0x47]));

    // The buttons wait while the upload's answer is read: the request is recorded before that.
    const remove = await screen.findByRole('button', { name: 'Remove the avatar' });
    await waitFor(() => {
      expect(remove).toBeEnabled();
    });
    await userEvent.click(remove);
    await waitFor(() => {
      expect(removals).toHaveLength(1);
    });
  });

  it('saves the agentic effort with the settings, and keeps or resets the agentic instructions on their own', async () => {
    assistantAnswer();
    datasetsAnswer([dataset()]);
    const requests = answer('put', '/api/v1/assistants/as1', assistant());
    // The template is kept as the API keeps it: what a read answers is what the last change left, whenever the page's
    // reads come. Answers swapped by the test instead let a late read after a save see the reset's state early.
    const shipped = { template: 'You are a research assistant.', isDefault: true };
    let template = shipped;
    answer('get', '/api/v1/assistants/as1/agentic-template', () => HttpResponse.json(template));
    const kept = answer('put', '/api/v1/assistants/as1/agentic-template', () => {
      template = { template: 'Compare clause by clause.', isDefault: false };
      return HttpResponse.json(template);
    });
    const reset = answer('delete', '/api/v1/assistants/as1/agentic-template', () => {
      template = shipped;
      return HttpResponse.json(template);
    });
    renderPanel();

    const instructions = await screen.findByRole('textbox', { name: 'Agentic instructions' });
    await waitFor(() => {
      expect(instructions).toHaveValue('You are a research assistant.');
    });
    expect(screen.getByText('The shipped instructions are in use.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reset to the shipped instructions' })).toBeDisabled();
    await userEvent.clear(instructions);
    await userEvent.type(instructions, 'Compare clause by clause.');
    await userEvent.click(screen.getByRole('button', { name: 'Save the instructions' }));

    expect(await screen.findByText("This assistant's own instructions are in use.")).toBeInTheDocument();
    expect(await kept[0]?.json()).toEqual({ template: 'Compare clause by clause.' });
    const resetButton = screen.getByRole('button', { name: 'Reset to the shipped instructions' });
    await waitFor(() => {
      expect(resetButton).toBeEnabled();
    });
    await userEvent.click(resetButton);
    await waitFor(() => {
      expect(reset).toHaveLength(1);
    });
    expect(await screen.findByText('The shipped instructions are in use.')).toBeInTheDocument();

    await userEvent.selectOptions(
      screen.getByRole('combobox', { name: 'Effort of a question that names none' }),
      'high',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect((await saved(requests)).agentic).toEqual({ model: null, effort: 'high' });
  });

  it('decides the embedding models and variable keys as the API does', () => {
    expect(
      embeddingModelsOf(
        ['ds1', 'ds2'],
        [dataset(), dataset({ id: 'ds2' }), dataset({ id: 'ds3', embeddingModel: 'x' })],
      ),
    ).toEqual(['embed@main@scripted']);
    expect(isVariableKey('_team1')).toBe(true);
    expect(isVariableKey('knowledge')).toBe(false);
    expect(isVariableKey('a-b')).toBe(false);
  });

  it('says so when the assistant cannot be loaded', async () => {
    answer('get', '/api/v1/assistants/as1', () =>
      problem(404, 'assistant.not_found', 'There is no assistant with this id.'),
    );
    datasetsAnswer([]);
    renderPanel();

    expect(await screen.findByText('The assistant could not be loaded')).toBeInTheDocument();
  });
});
