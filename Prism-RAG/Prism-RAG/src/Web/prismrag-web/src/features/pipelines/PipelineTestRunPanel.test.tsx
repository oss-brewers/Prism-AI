import type { ServerEvent } from '@prismrag/client';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';

import type { PipelineTestEvent } from '@/api/pipelines';
import { renderWithProviders } from '@/test/render';

import { inspect, PipelineTestRunPanel } from './PipelineTestRunPanel';

function event(type: string, data: PipelineTestEvent): ServerEvent<PipelineTestEvent> {
  return { id: undefined, event: type, data };
}

/** The test run of a pipeline on a sample file. */
describe('PipelineTestRunPanel', () => {
  it('runs the sample, shows each stage as it ends, and then what it made', async () => {
    const sent: string[] = [];
    const streamer = async function* (pipeline: string, sample: File): AsyncGenerator<ServerEvent<PipelineTestEvent>> {
      sent.push(`${pipeline}:${sample.name}`);
      await Promise.resolve();
      yield event('stage.started', { nodeId: 'parse' });
      yield event('stage.completed', { nodeId: 'parse' });
      yield event('stage.started', { nodeId: 'chunk' });
      yield event('stage.failed', { nodeId: 'chunk' });
      yield event('test.completed', {
        status: 'failed',
        stages: [{ nodeId: 'parse', stage: 'parser', output: { blocks: 3 } }],
        error: 'The chunker failed.',
      });
    };
    renderWithProviders(<PipelineTestRunPanel pipelineId="pl_1" streamer={streamer} />);

    await userEvent.upload(
      screen.getByLabelText('Sample file'),
      new File(['hello'], 'note.txt', { type: 'text/plain' }),
    );
    await userEvent.click(screen.getByRole('button', { name: 'Run test' }));

    const parse = await screen.findByRole('listitem', { name: 'parse' });
    expect(await within(parse).findByText('parse (parser)')).toBeInTheDocument();
    expect(within(parse).getByText(/"blocks": 3/)).toBeInTheDocument();
    expect(within(screen.getByRole('listitem', { name: 'chunk' })).getByText('Failed')).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent('The chunker failed.');
    expect(sent).toEqual(['pl_1:note.txt']);
  });

  it('says a run succeeded, and that a stream that broke failed', async () => {
    let fail = false;
    const streamer = async function* (): AsyncGenerator<ServerEvent<PipelineTestEvent>> {
      await Promise.resolve();
      if (fail) {
        throw new Error('The pipeline was not found.');
      }

      yield event('test.completed', { status: 'succeeded', stages: [] });
    };
    renderWithProviders(<PipelineTestRunPanel pipelineId="pl_1" streamer={streamer} />);
    await userEvent.upload(screen.getByLabelText('Sample file'), new File(['x'], 'a.txt'));
    await userEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByRole('status')).toHaveTextContent(
      'The test run succeeded; nothing was written to a dataset.',
    );

    fail = true;
    await userEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('The pipeline was not found.');
    expect(inspect({ text: 'x'.repeat(50) }, 20)).toMatch(/…$/);
  });
});
