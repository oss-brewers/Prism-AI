import { act, screen } from '@testing-library/react';
import { AppsRegular } from '@fluentui/react-icons';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/api/problems';
import { expectAccessible } from '@/test/a11y';
import { renderUi } from '@/test/render';
import { Button } from './primitives';
import { EmptyState, ErrorState, Loadable, SkeletonRows, useDelayed } from './States';

function problem(code: string, extra: Partial<ApiError['problem']> = {}) {
  return new ApiError({ status: 400, code, title: code, retryable: false, ...extra });
}

describe('EmptyState', () => {
  it('says what the list is for and offers the action that fills it', async () => {
    renderUi(<EmptyState icon={AppsRegular} title="No apps yet" body="Publish a design as an app." action={<Button>Publish</Button>} />);
    expect(screen.getByRole('heading', { name: 'No apps yet' })).toBeInTheDocument();
    expect(screen.getByText('Publish a design as an app.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Publish' })).toBeInTheDocument();
    await expectAccessible();
  });
});

describe('ErrorState', () => {
  it('says a known code in words, offers its step, and keeps the trace behind Details', async () => {
    const onRetry = vi.fn();
    const { user } = renderUi(<ErrorState error={problem('studio.plane.unavailable', { retryable: true, traceId: 'trace-9', details: { component: 'Prism Gateway' } })} onRetry={onRetry} />);
    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent("Prism Gateway isn't answering. Your work is safe.");
    expect(screen.queryByText('Trace: trace-9')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Try again' }));
    expect(onRetry).toHaveBeenCalledOnce();
    await user.click(screen.getByRole('button', { name: 'Details' }));
    expect(screen.getByText('Trace: trace-9')).toBeInTheDocument();
    expect(screen.getByText('Code: studio.plane.unavailable')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Copy details' }));
    expect(await screen.findByRole('button', { name: 'Copied' })).toBeInTheDocument();
    await expectAccessible();
  });

  it('falls back to the problem\'s own detail for a code it does not know', () => {
    renderUi(<ErrorState error={problem('model.context_length', { detail: 'The prompt is longer than the model allows.' })} />);
    expect(screen.getByRole('alert')).toHaveTextContent('The prompt is longer than the model allows.');
  });

  it('counts down a rate limit and enables Retry when it ends', () => {
    vi.useFakeTimers();
    try {
      renderUi(<ErrorState error={problem('studio.rate_limited', { status: 429, retryable: true, retryAfterSeconds: 2 })} onRetry={() => undefined} />);
      expect(screen.getByRole('alert')).toHaveTextContent('Too many requests — try again in 2 seconds.');
      expect(screen.getByRole('button', { name: 'Try again in 2 s' })).toBeDisabled();
      act(() => { vi.advanceTimersByTime(1000); });
      expect(screen.getByRole('button', { name: 'Try again in 1 s' })).toBeDisabled();
      act(() => { vi.advanceTimersByTime(1000); });
      expect(screen.getByRole('button', { name: 'Try again' })).toBeEnabled();
    } finally {
      vi.useRealTimers();
    }
  });

  it('offers to sign in again when the session has ended, and names who can when forbidden', () => {
    const { unmount } = renderUi(<ErrorState error={problem('studio.auth.required', { status: 401 })} />);
    expect(screen.getByRole('link', { name: 'Sign in again' }).getAttribute('href')).toMatch(/^\/sign-in\?return=/);
    unmount();
    renderUi(<ErrorState error={problem('studio.auth.forbidden', { status: 403 })} />);
    expect(screen.getByText('Ask an administrator of this workspace.')).toBeInTheDocument();
  });

  it('says an unexpected error is ours', () => {
    renderUi(<ErrorState error={new TypeError('x is undefined')} />);
    expect(screen.getByRole('alert')).toHaveTextContent('Something went wrong on our side.');
  });
});

describe('Skeletons', () => {
  function Delayed({ active }: { active: boolean }) {
    return <span>{useDelayed(active) ? 'shown' : 'hidden'}</span>;
  }

  it('appear only after 150 ms, so a fast answer shows none', () => {
    vi.useFakeTimers();
    try {
      const { rerender } = renderUi(<Delayed active />);
      expect(screen.getByText('hidden')).toBeInTheDocument();
      act(() => { vi.advanceTimersByTime(150); });
      expect(screen.getByText('shown')).toBeInTheDocument();
      rerender(<Delayed active={false} />);
      expect(screen.queryByText('shown')).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it('are named for a screen reader', async () => {
    renderUi(<SkeletonRows label="Loading runs" />);
    expect(screen.getByLabelText('Loading runs')).toBeInTheDocument();
    await expectAccessible();
  });

  it('give way to the content or fail in place', async () => {
    const refetch = vi.fn();
    const { rerender } = renderUi(<Loadable query={{ isPending: false, isError: true, error: problem('studio.internal', { retryable: true }), data: undefined, refetch }} loadingLabel="Loading">{() => 'never'}</Loadable>);
    expect(screen.getByRole('alert')).toHaveTextContent('Something went wrong on our side.');
    rerender(<Loadable query={{ isPending: false, isError: false, error: null, data: 'ready', refetch }} loadingLabel="Loading">{(d) => d}</Loadable>);
    expect(await screen.findByText('ready')).toBeInTheDocument();
  });
});
