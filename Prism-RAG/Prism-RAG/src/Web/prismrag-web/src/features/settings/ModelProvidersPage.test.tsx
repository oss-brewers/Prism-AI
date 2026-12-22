import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import { HttpResponse, answer, problem, signedIn, profile, workspace } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { findDialog, renderWithProviders } from '@/test/render';

import { DefaultModelsPanel } from './DefaultModelsPanel';
import { ModelPlaygroundDialog } from './ModelPlaygroundDialog';
import { ModelProvidersPage } from './ModelProvidersPage';

async function dialogClosed() {
  await waitFor(() => {
    expect(document.querySelector('[role="dialog"]')).toBeNull();
  });
}

const provider = {
  id: 'acme',
  displayName: 'Acme models',
  capabilities: ['chat', 'embedding'],
  settingsSchema: {
    type: 'object',
    properties: {
      organisation: { type: 'string', title: 'Organisation' },
      retries: { type: 'integer', title: 'Retries' },
    },
    required: ['organisation'],
  },
  regions: [],
};

const instance = {
  id: '0198c8f5-1b2c-7000-8000-000000000001',
  providerId: 'acme',
  name: 'main',
  baseUrl: 'https://models.example.com',
  region: null,
  settings: { organisation: 'acme-org' },
  credentialHint: 'sk-…7f3a',
  credentialVersion: 1,
  createdAt: '2026-11-27T09:00:00Z',
  updatedAt: '2026-11-27T09:00:00Z',
};

const chatModel = {
  reference: 'acme-chat@main@acme',
  name: 'acme-chat',
  capabilities: ['chat', 'streaming'],
  contextWindow: 8192,
  maxOutputTokens: 1024,
  embeddingDimensions: null,
  selectableDimensions: null,
  tokenizerId: null,
  enabled: true,
  source: 'discovered',
  stale: false,
};

const embeddingModel = {
  ...chatModel,
  reference: 'acme-embed@main@acme',
  name: 'acme-embed',
  capabilities: ['embedding'],
  embeddingDimensions: 64,
};

const rerankModel = {
  ...chatModel,
  reference: 'acme-rerank@main@acme',
  name: 'acme-rerank',
  capabilities: ['rerank'],
};

const speechModel = {
  ...chatModel,
  reference: 'acme-speech@main@acme',
  name: 'acme-speech',
  capabilities: ['speech-to-text', 'text-to-speech'],
};

const defaults = [
  { capability: 'chat', model: null },
  { capability: 'embedding', model: 'acme-embed@main@acme' },
];

const usable = [
  {
    reference: 'acme-chat@main@acme',
    name: 'acme-chat',
    instanceId: instance.id,
    instanceName: 'main',
    providerId: 'acme',
    capabilities: ['chat'],
    contextWindow: 8192,
    embeddingDimensions: null,
  },
  {
    reference: 'acme-embed@main@acme',
    name: 'acme-embed',
    instanceId: instance.id,
    instanceName: 'main',
    providerId: 'acme',
    capabilities: ['embedding'],
    contextWindow: 512,
    embeddingDimensions: 64,
  },
];

/** The routes the page reads, for an owner of a team workspace with one instance. */
function asOwner(instances = [instance], balance: Record<string, unknown> = { supported: false }) {
  signedIn(profile(), [workspace({ id: 'ws_team', name: 'Team', isPersonal: false, role: 'owner' })]);
  useSessionStore.getState().setWorkspace('ws_team');
  answer('get', '/api/v1/model-providers', [provider]);
  answer('get', '/api/v1/provider-instances', instances);
  answer('get', `/api/v1/provider-instances/${instance.id}/balance`, balance);
  answer('get', `/api/v1/provider-instances/${instance.id}/models`, [chatModel, embeddingModel]);
  answer('get', '/api/v1/default-models', defaults);
  answer('get', '/api/v1/models', usable);
}

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
});

describe('ModelProvidersPageTests', () => {
  it('renders the catalogue, the instances with their models, and the defaults without accessibility violations', async () => {
    asOwner();

    const { container } = renderWithProviders(<ModelProvidersPage />);

    expect(await screen.findByRole('button', { name: 'Add Acme models' })).toBeTruthy();
    expect(await screen.findByRole('heading', { name: 'main' })).toBeInTheDocument();
    expect(await screen.findByRole('cell', { name: 'acme-chat' })).toBeInTheDocument();
    expect(screen.getByText('Key: sk-…7f3a')).toBeInTheDocument();
    expect(await screen.findByRole('combobox', { name: 'Embedding' })).toHaveTextContent('acme-embed (default)');
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('shows the balance of an instance whose provider says it, and nothing otherwise', async () => {
    asOwner([instance], { supported: true, amount: 12.5, currency: 'USD' });

    renderWithProviders(<ModelProvidersPage />);

    expect(await screen.findByText('Balance: 12.50 USD')).toBeInTheDocument();
  });

  it('hides the balance of an instance whose provider cannot say it', async () => {
    asOwner();

    renderWithProviders(<ModelProvidersPage />);

    expect(await screen.findByRole('heading', { name: 'main' })).toBeInTheDocument();
    expect(await screen.findByText('Key: sk-…7f3a')).toBeInTheDocument();
    expect(screen.queryByText(/^Balance:/)).toBeNull();
  });

  it('adds an instance only once the fields its provider requires are filled in', async () => {
    asOwner([]);
    const created = answer('post', '/api/v1/provider-instances', instance, 201);

    renderWithProviders(<ModelProvidersPage />);
    await userEvent.click(await screen.findByRole('button', { name: 'Add Acme models' }));
    const { dialog } = await findDialog();
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Name/, hidden: true }), 'main');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add provider', hidden: true }));

    expect(within(dialog).getByText('This field is required.')).toBeInTheDocument();
    expect(created).toHaveLength(0);

    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Organisation/, hidden: true }), 'acme-org');
    await userEvent.type(within(dialog).getByLabelText(/^API key/), 'sk-new');
    await userEvent.type(within(dialog).getByRole('spinbutton', { name: /^Retries/, hidden: true }), '2');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add provider', hidden: true }));

    await waitFor(() => {
      expect(created).toHaveLength(1);
    });
    expect(await created[0]?.json()).toEqual({
      providerId: 'acme',
      name: 'main',
      baseUrl: null,
      region: null,
      settings: { organisation: 'acme-org', retries: '2' },
      apiKey: 'sk-new',
    });
    expect(created[0]?.headers.get('X-Workspace-Id')).toBe('ws_team');
    await dialogClosed();
  });

  it('never fills in the stored key when an instance is edited, and keeps it when the field is left empty', async () => {
    asOwner();
    const updated = answer('patch', `/api/v1/provider-instances/${instance.id}`, instance);

    renderWithProviders(<ModelProvidersPage />);
    await userEvent.click(await screen.findByRole('button', { name: 'Edit' }));
    const { dialog } = await findDialog();

    const key = within(dialog).getByLabelText(/^API key \(leave empty/);
    expect(key).toHaveValue('');
    expect(key).toHaveAttribute('type', 'password');
    expect(within(dialog).getByRole('textbox', { name: /^Organisation/, hidden: true })).toHaveValue('acme-org');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save', hidden: true }));

    await waitFor(() => {
      expect(updated).toHaveLength(1);
    });
    const body = (await updated[0]?.json()) as Record<string, unknown>;
    expect(body).not.toHaveProperty('apiKey');
    expect(body.settings).toEqual({ organisation: 'acme-org' });
    await dialogClosed();
  });

  it('shows the success and the failure of a connection check', async () => {
    asOwner();
    let calls = 0;
    answer('post', `/api/v1/provider-instances/${instance.id}/check`, () => {
      calls += 1;
      return calls === 1
        ? HttpResponse.json({ succeeded: true, message: null, latencyMilliseconds: 12.4 })
        : HttpResponse.json({ succeeded: false, message: 'The provider refused the key.', latencyMilliseconds: null });
    });

    renderWithProviders(<ModelProvidersPage />);
    await userEvent.click(await screen.findByRole('button', { name: 'Check connection' }));
    expect(await screen.findByText('Connected in 12 ms.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Check connection' }));
    expect(await screen.findByText('The connection failed: The provider refused the key.')).toBeInTheDocument();
  });

  it('turns a model off through the API', async () => {
    asOwner();
    const toggled = answer('patch', `/api/v1/provider-instances/${instance.id}/models/acme-chat`, {
      ...chatModel,
      enabled: false,
    });

    renderWithProviders(<ModelProvidersPage />);
    await userEvent.click(await screen.findByRole('switch', { name: 'Enable acme-chat' }));

    await waitFor(() => {
      expect(toggled).toHaveLength(1);
    });
    expect(await toggled[0]?.json()).toEqual({ enabled: false });
  });

  it('adds a model by hand with the capabilities ticked', async () => {
    asOwner();
    const added = answer(
      'post',
      `/api/v1/provider-instances/${instance.id}/models`,
      { ...chatModel, name: 'hand-made', source: 'manual' },
      201,
    );

    renderWithProviders(<ModelProvidersPage />);
    await userEvent.click(await screen.findByRole('button', { name: 'Add a model by hand' }));
    const { dialog } = await findDialog();
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Model name/, hidden: true }), 'hand-made');
    await userEvent.type(within(dialog).getByRole('spinbutton', { name: /^Context window/, hidden: true }), '4096');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add model', hidden: true }));
    expect(within(dialog).getByText('Choose at least one capability.')).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('checkbox', { name: 'Chat', hidden: true }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add model', hidden: true }));

    await waitFor(() => {
      expect(added).toHaveLength(1);
    });
    expect(await added[0]?.json()).toEqual({
      name: 'hand-made',
      capabilities: ['chat'],
      contextWindow: 4096,
      maxOutputTokens: null,
      embeddingDimensions: null,
    });
    await dialogClosed();
  });

  it('removes an instance after confirming', async () => {
    asOwner();
    const removed = answer('delete', `/api/v1/provider-instances/${instance.id}`, null, 204);

    renderWithProviders(<ModelProvidersPage />);
    await userEvent.click(await screen.findByRole('button', { name: 'Remove' }));
    const { dialog, button } = await findDialog();
    expect(within(dialog).getByText(/The models of main stop working at once/)).toBeInTheDocument();
    await userEvent.click(button('Remove'));

    await waitFor(() => {
      expect(removed).toHaveLength(1);
    });
    await dialogClosed();
  });

  it('shows a member who may not manage providers only the defaults', async () => {
    signedIn(profile(), [workspace({ id: 'ws_team', name: 'Team', isPersonal: false, role: 'viewer' })]);
    useSessionStore.getState().setWorkspace('ws_team');
    answer('get', '/api/v1/default-models', defaults);
    answer('get', '/api/v1/models', usable);

    renderWithProviders(<ModelProvidersPage />);

    expect(
      await screen.findByText('Only the owners and admins of a workspace connect providers and choose its models.'),
    ).toBeInTheDocument();
    expect(await screen.findByRole('combobox', { name: 'Embedding' })).toBeDisabled();
    expect(screen.queryByRole('button', { name: /^Reset/ })).not.toBeInTheDocument();
  });
});

describe('DefaultModelsPanelTests', () => {
  it('sets and resets a default per capability', async () => {
    asOwner();
    const set = answer('put', '/api/v1/default-models/chat', { capability: 'chat', model: 'acme-chat@main@acme' });
    const reset = answer('delete', '/api/v1/default-models/embedding', null, 204);

    renderWithProviders(<DefaultModelsPanel canManage />);
    await userEvent.click(await screen.findByRole('combobox', { name: 'Chat' }));
    await userEvent.click(await screen.findByRole('option', { name: 'acme-chat' }));
    await userEvent.click(screen.getByRole('button', { name: 'Reset Embedding' }));

    await waitFor(() => {
      expect(set).toHaveLength(1);
      expect(reset).toHaveLength(1);
    });
    expect(await set[0]?.json()).toEqual({ model: 'acme-chat@main@acme' });
  });

  it('shows the refusal of a default', async () => {
    asOwner();
    answer('put', '/api/v1/default-models/chat', () => problem(422, 'model.disabled', 'The model is disabled.'));

    renderWithProviders(<DefaultModelsPanel canManage />);
    await userEvent.click(await screen.findByRole('combobox', { name: 'Chat' }));
    await userEvent.click(await screen.findByRole('option', { name: 'acme-chat' }));

    expect(await screen.findByText('The model is disabled.')).toBeInTheDocument();
  });
});

/** An event stream, as the playground's chat route answers. */
function stream(events: readonly (readonly [string, Record<string, unknown>])[]) {
  const text = events
    .map(
      ([name, data], index) =>
        `id: ${String(index + 1)}\nevent: ${name}\ndata: ${JSON.stringify({ schemaVersion: 1, ...data })}\n\n`,
    )
    .join('');
  return new HttpResponse(text, { headers: { 'Content-Type': 'text/event-stream' } });
}

describe('ModelPlaygroundDialogTests', () => {
  it('streams the answer of a prompt with its reasoning and usage', async () => {
    signedIn();
    const asked = answer('post', '/api/v1/models/chat', () =>
      stream([
        ['reasoning.delta', { text: 'Adding.' }],
        ['content.delta', { text: 'Two and two ' }],
        ['content.delta', { text: 'is four.' }],
        ['usage', { usage: { inputTokens: 7, outputTokens: 4, durationMilliseconds: 400 } }],
        ['message.completed', { finishReason: 'stop' }],
      ]),
    );

    renderWithProviders(<ModelPlaygroundDialog model={chatModel} onClose={() => undefined} />);
    const { dialog } = await findDialog();
    await userEvent.type(
      within(dialog).getByRole('textbox', { name: /^Prompt/, hidden: true }),
      'What is two and two?',
    );
    await userEvent.click(within(dialog).getByRole('button', { name: 'Send', hidden: true }));

    expect(await within(dialog).findByText('Two and two is four.')).toBeInTheDocument();
    expect(within(dialog).getByText('Reasoning: Adding.')).toBeInTheDocument();
    expect(await within(dialog).findByText('7 tokens in, 4 out, 0.4 s')).toBeInTheDocument();
    expect(await asked[0]?.json()).toEqual({ model: 'acme-chat@main@acme', prompt: 'What is two and two?' });
    expect(asked[0]?.headers.get('X-CSRF-TOKEN')).toBe('csrf-token');
  });

  it('shows a failure before and after the answer began', async () => {
    signedIn();
    let calls = 0;
    answer('post', '/api/v1/models/chat', () => {
      calls += 1;
      return calls === 1
        ? problem(503, 'model.unavailable', 'The model provider is not answering.')
        : stream([
            ['content.delta', { text: 'Half' }],
            ['error', { code: 'model.unavailable', detail: 'The connection dropped.' }],
          ]);
    });

    renderWithProviders(<ModelPlaygroundDialog model={chatModel} onClose={() => undefined} />);
    const { dialog } = await findDialog();
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Prompt/, hidden: true }), 'Hello?');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Send', hidden: true }));
    expect(await within(dialog).findByText('The model provider is not answering.')).toBeInTheDocument();

    await userEvent.click(within(dialog).getByRole('button', { name: 'Send', hidden: true }));
    expect(await within(dialog).findByText('The connection dropped.')).toBeInTheDocument();
    expect(within(dialog).getByText('Half')).toBeInTheDocument();
  });

  it('ranks documents with a rerank model and shows them best first', async () => {
    signedIn();
    const ranked = answer('post', '/api/v1/models/rerank', {
      model: 'acme-rerank@main@acme',
      results: [
        { index: 1, document: 'cats purr', score: 0.91 },
        { index: 0, document: 'dogs bark', score: 0.12 },
      ],
      usage: { inputTokens: 0, outputTokens: 0, durationMilliseconds: 300 },
    });

    renderWithProviders(<ModelPlaygroundDialog model={rerankModel} onClose={() => undefined} />);
    const { dialog } = await findDialog();
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Query/, hidden: true }), 'cats');
    await userEvent.type(
      within(dialog).getByRole('textbox', { name: /^Documents/, hidden: true }),
      'dogs bark{enter}cats purr',
    );
    await userEvent.click(within(dialog).getByRole('button', { name: 'Rank', hidden: true }));

    expect(await within(dialog).findByText('0.910 cats purr')).toBeInTheDocument();
    expect(within(dialog).getByText('0.120 dogs bark')).toBeInTheDocument();
    expect(within(dialog).getByText('0.3 s')).toBeInTheDocument();
    expect(await ranked[0]?.json()).toEqual({
      model: 'acme-rerank@main@acme',
      query: 'cats',
      documents: ['dogs bark', 'cats purr'],
    });
  });

  it('offers a tab for each test a model can take, and transcribes a recording', async () => {
    signedIn();
    const transcribed = answer('post', '/api/v1/speech/transcriptions', {
      text: 'Hello there.',
      language: 'en',
      durationSeconds: 1.5,
    });

    renderWithProviders(<ModelPlaygroundDialog model={speechModel} onClose={() => undefined} />);
    const { dialog } = await findDialog();
    expect(within(dialog).getAllByRole('tab', { hidden: true })).toHaveLength(2);
    expect(within(dialog).getByRole('tab', { name: 'Transcription', hidden: true })).toBeInTheDocument();
    expect(within(dialog).getByRole('tab', { name: 'Synthesis', hidden: true })).toBeInTheDocument();
    const recording = new File([new Uint8Array([1, 2, 3])], 'hello.wav', { type: 'audio/wav' });
    await userEvent.upload(within(dialog).getByLabelText(/^Recording/), recording);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Transcribe', hidden: true }));

    expect(await within(dialog).findByText('Hello there.')).toBeInTheDocument();
    expect(within(dialog).getByText('Language: en')).toBeInTheDocument();
    expect(new URL(transcribed[0]?.url ?? '').searchParams.get('model')).toBe('acme-speech@main@acme');
    expect(transcribed[0]?.headers.get('Content-Type')).toBe('audio/wav');
  });

  it('reads a text aloud with a speech model and plays it', async () => {
    signedIn();
    Object.defineProperty(URL, 'createObjectURL', { configurable: true, value: () => 'blob:spoken' });
    Object.defineProperty(URL, 'revokeObjectURL', { configurable: true, value: () => undefined });
    const spoken = answer(
      'post',
      '/api/v1/speech/synthesis',
      () => new HttpResponse(new Uint8Array([73, 68, 51]), { headers: { 'Content-Type': 'audio/mpeg' } }),
    );

    renderWithProviders(<ModelPlaygroundDialog model={speechModel} onClose={() => undefined} />);
    const { dialog } = await findDialog();
    await userEvent.click(within(dialog).getByRole('tab', { name: 'Synthesis', hidden: true }));
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Text to read aloud/, hidden: true }), 'Hello.');
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Voice/, hidden: true }), 'alloy');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Read aloud', hidden: true }));

    expect(await within(dialog).findByLabelText('The text read aloud')).toHaveAttribute('src', 'blob:spoken');
    expect(await spoken[0]?.json()).toEqual({ model: 'acme-speech@main@acme', text: 'Hello.', voice: 'alloy' });
  });

  it('embeds the texts, one a line, and shows the vectors', async () => {
    signedIn();
    const embedded = answer('post', '/api/v1/models/embed', {
      model: 'acme-embed@main@acme',
      dimensions: 3,
      vectors: [
        [0.1, 0.2, 0.3],
        [0.4, 0.5, 0.6],
      ],
      usage: { inputTokens: 4, outputTokens: 0, durationMilliseconds: 120 },
    });

    renderWithProviders(<ModelPlaygroundDialog model={embeddingModel} onClose={() => undefined} />);
    const { dialog } = await findDialog();
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Texts/, hidden: true }), 'first{enter}second');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Embed', hidden: true }));

    expect(await within(dialog).findByText('2 vectors of 3 dimensions')).toBeInTheDocument();
    expect(within(dialog).getByText('second: 0.4000, 0.5000, 0.6000')).toBeInTheDocument();
    expect(await embedded[0]?.json()).toEqual({ model: 'acme-embed@main@acme', inputs: ['first', 'second'] });
  });
});
