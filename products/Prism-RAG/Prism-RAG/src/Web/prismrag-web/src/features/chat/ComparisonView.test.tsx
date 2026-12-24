import type { ServerEvent } from '@prismrag/client';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';

import type { CompletionEvent, CompletionRequest } from '@/api/assistants';
import type { UsableModel } from '@/api/models';
import { findAccessibilityViolations } from '@/test/a11y';
import { renderWithProviders } from '@/test/render';

import { ComparisonView } from './ComparisonView';
import type { CompletionStreamer } from './useCompletionStream';

const models = ['alpha', 'beta', 'gamma'].map(
  (name) =>
    ({
      reference: `${name}@main@scripted`,
      name,
      instanceName: 'main',
      providerId: 'scripted',
      capabilities: ['chat', 'streaming'],
    }) as unknown as UsableModel,
);

/** A gate a test opens to let a stream go on. */
function gate() {
  let open: () => void = () => undefined;
  const opened = new Promise<void>((resolve) => {
    open = resolve;
  });
  return { open, opened };
}

function event(name: string, data: Partial<CompletionEvent>): ServerEvent<CompletionEvent> {
  return { event: name, data: { schemaVersion: 1, ...data } } as ServerEvent<CompletionEvent>;
}

describe('ComparisonViewTests', () => {
  it('streams the three columns independently, each with its own model, none stored', async () => {
    const gates = new Map(models.map((model) => [model.reference, gate()]));
    const asked: CompletionRequest[] = [];
    const stream: CompletionStreamer = async function* (_assistant, request) {
      asked.push(request);
      const model = request.chatModel ?? '';
      yield event('content.delta', { text: `${model} starts. ` });
      await gates.get(model)?.opened;
      yield event('content.delta', { text: `${model} ends.` });
      yield event('message.completed', { finishReason: 'stop' });
    };
    const { container } = renderWithProviders(
      <ComparisonView assistant="as1" models={models} defaultModel="alpha@main@scripted" stream={stream} />,
    );

    for (const [index, name] of ['beta', 'gamma'].entries()) {
      const column = screen.getByRole('group', { name: `Model ${String(index + 2)}` });
      await userEvent.click(within(column).getByRole('combobox'));
      await userEvent.click(await screen.findByRole('option', { name }));
    }

    await userEvent.type(screen.getByRole('textbox', { name: 'Your question' }), 'Which is best?');
    await userEvent.click(screen.getByRole('button', { name: 'Ask every model' }));

    const column = (number: number) => screen.getByRole('group', { name: `Model ${String(number)}` });
    expect(await within(column(1)).findByText('alpha@main@scripted starts.')).toBeInTheDocument();
    expect(await within(column(3)).findByText('gamma@main@scripted starts.')).toBeInTheDocument();

    // The second column finishes while the others still wait.
    gates.get('beta@main@scripted')?.open();
    expect(
      await within(column(2)).findByText('beta@main@scripted starts. beta@main@scripted ends.'),
    ).toBeInTheDocument();
    expect(within(column(1)).queryByText(/alpha@main@scripted ends/)).not.toBeInTheDocument();
    expect(within(column(3)).queryByText(/gamma@main@scripted ends/)).not.toBeInTheDocument();

    gates.get('alpha@main@scripted')?.open();
    gates.get('gamma@main@scripted')?.open();
    await waitFor(() => {
      expect(within(column(1)).getByText('alpha@main@scripted starts. alpha@main@scripted ends.')).toBeInTheDocument();
    });
    expect(asked.map((request) => [request.chatModel, request.store, request.question])).toEqual([
      ['alpha@main@scripted', false, 'Which is best?'],
      ['beta@main@scripted', false, 'Which is best?'],
      ['gamma@main@scripted', false, 'Which is best?'],
    ]);
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('shows the problem of a column whose answer fails, and the others go on', async () => {
    const stream: CompletionStreamer = async function* (_assistant, request) {
      await Promise.resolve();
      if (request.chatModel === 'beta@main@scripted') {
        yield event('error', { code: 'model.unavailable', detail: 'The model is down.' });
        return;
      }

      if (request.chatModel === 'gamma@main@scripted') {
        throw new Error('The stream broke.');
      }

      yield event('content.delta', { text: 'Fine [ID:1].' });
    };
    renderWithProviders(
      <ComparisonView assistant="as1" models={models} defaultModel="alpha@main@scripted" stream={stream} />,
    );
    for (const [index, name] of ['beta', 'gamma'].entries()) {
      const column = screen.getByRole('group', { name: `Model ${String(index + 2)}` });
      await userEvent.click(within(column).getByRole('combobox'));
      await userEvent.click(await screen.findByRole('option', { name }));
    }

    await userEvent.type(screen.getByRole('textbox', { name: 'Your question' }), 'Hello?');
    await userEvent.click(screen.getByRole('button', { name: 'Ask every model' }));

    expect(await screen.findByText('Fine.')).toBeInTheDocument();
    expect(await screen.findByText('The model is down.')).toBeInTheDocument();
    expect(await screen.findByText(/The stream broke/)).toBeInTheDocument();
  });
});
