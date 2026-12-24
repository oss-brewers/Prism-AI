import { ApiError } from '@prismrag/client';
import { screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import { renderWithProviders } from '@/test/render';

import { ErrorState, nextStepOf } from './ErrorState';

/** A failed answer of the API as the client reports it. */
function failure(status: number, traceId?: string) {
  return new ApiError(status, `test.${String(status)}`, 'The dataset was not found.', {}, traceId);
}

describe('ErrorStateTests', () => {
  it('says what failed, what happened, what to do next and the trace id, and is announced', () => {
    renderWithProviders(<ErrorState title="The dataset could not be loaded" error={failure(404, 'trace-1')} />);

    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent('The dataset could not be loaded');
    expect(alert).toHaveTextContent('The dataset was not found.');
    expect(alert).toHaveTextContent(
      'It may have been deleted, or the link is out of date. Open it again from its list.',
    );
    expect(alert).toHaveTextContent('Trace id for support: trace-1');
  });

  it('gives a next step by the status of the failure', () => {
    expect(nextStepOf(failure(0))).toBe('network');
    expect(nextStepOf(failure(401))).toBe('unauthenticated');
    expect(nextStepOf(failure(403))).toBe('forbidden');
    expect(nextStepOf(failure(409))).toBe('conflict');
    expect(nextStepOf(failure(412))).toBe('conflict');
    expect(nextStepOf(failure(422))).toBe('validation');
    expect(nextStepOf(failure(413))).toBe('tooLarge');
    expect(nextStepOf(failure(429))).toBe('rateLimited');
    expect(nextStepOf(failure(503))).toBe('unavailable');
    expect(nextStepOf(failure(500))).toBe('server');
    expect(nextStepOf(failure(418))).toBeUndefined();
    expect(nextStepOf(new Error('Plain'))).toBeUndefined();
  });

  it('shows a message of its own, with no next step, and the actions given', () => {
    renderWithProviders(
      <ErrorState title="Conflict" message="Someone changed it." actions={<button type="button">Reload</button>} />,
    );

    expect(screen.getByRole('alert')).toHaveTextContent('Someone changed it.');
    expect(screen.getByRole('button', { name: 'Reload' })).toBeInTheDocument();
  });
});
