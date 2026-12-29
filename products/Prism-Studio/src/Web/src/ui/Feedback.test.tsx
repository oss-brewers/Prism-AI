import { screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/api/problems';
import { usePreferences } from '@/lib/preferences';
import { expectAccessible } from '@/test/a11y';
import { renderUi } from '@/test/render';
import { CodeBlock } from './CodeBlock';
import { OperationCard } from './OperationCard';
import { Button } from './primitives';
import { useNotify } from './Toaster';

function Notifier({ onUndo }: { onUndo: () => void }) {
  const notify = useNotify();
  return (
    <>
      <Button onClick={() => notify.undoable('Deleted node Lookup order', onUndo)}>Delete</Button>
      <Button onClick={() => notify.success('Published version 3')}>Publish</Button>
      <Button onClick={() => notify.error(new ApiError({ status: 409, code: 'studio.inbox.already_decided', title: 'x', retryable: false, details: { person: 'Sam' } }))}>Decide</Button>
    </>
  );
}

describe('Toasts', () => {
  it('say what happened out of sight, and offer Undo for what can be undone', async () => {
    const onUndo = vi.fn();
    const { user } = renderUi(<Notifier onUndo={onUndo} />);
    await user.click(screen.getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('Deleted node Lookup order')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Undo' }));
    expect(onUndo).toHaveBeenCalledOnce();
  });

  it('show an error\'s sentence', async () => {
    const { user } = renderUi(<Notifier onUndo={() => undefined} />);
    await user.click(screen.getByRole('button', { name: 'Decide' }));
    expect(await screen.findByText('Sam already decided this.')).toBeInTheDocument();
  });

  it('show one at a time', async () => {
    const { user } = renderUi(<Notifier onUndo={() => undefined} />);
    await user.click(screen.getByRole('button', { name: 'Publish' }));
    await user.click(screen.getByRole('button', { name: 'Decide' }));
    expect(await screen.findByText('Published version 3')).toBeInTheDocument();
    expect(screen.queryByText('Sam already decided this.')).not.toBeInTheDocument();
  });
});

describe('OperationCard', () => {
  it('follows an operation\'s steps and outcome', async () => {
    const { rerender } = renderUi(<OperationCard title="Setting up Finance operations" operation={{ state: 'running', progress: 0.5, steps: [{ name: 'Tenant in Prism-Agents', state: 'succeeded' }, { name: 'Tenant in Prism Gateway', state: 'running' }] }} />);
    expect(screen.getByRole('progressbar', { name: '50 % done' })).toBeInTheDocument();
    expect(screen.getByRole('list', { name: 'Steps' })).toHaveTextContent('Tenant in Prism-AgentsSucceeded');
    await expectAccessible();
    rerender(<OperationCard title="Setting up Finance operations" operation={{ state: 'failed', error: { code: 'studio.plane.unavailable', message: 'Gateway down' } }} />);
    expect(await screen.findByRole('alert')).toBeInTheDocument();
    expect(screen.queryByRole('progressbar')).not.toBeInTheDocument();
  });
});

describe('CodeBlock', () => {
  it('shows the code at once, highlights it when the highlighter loads, and copies it', async () => {
    const write = vi.spyOn(navigator.clipboard, 'writeText');
    const { user, container } = renderUi(<CodeBlock code={'{ "ok": true }'} language="json" />);
    expect(screen.getByRole('region', { name: 'Code, json' })).toHaveTextContent('{ "ok": true }');
    await waitFor(() => expect(container.querySelector('pre.shiki')).not.toBeNull(), { timeout: 10_000 });
    expect(container.querySelector('[style*="color"]')).not.toBeNull();
    await user.click(screen.getByRole('button', { name: 'Copy code' }));
    expect(write).toHaveBeenCalledWith('{ "ok": true }');
    await expectAccessible();
  });

  it('stays plain in the high-contrast theme', async () => {
    usePreferences.getState().setTheme('high-contrast');
    const { container } = renderUi(<CodeBlock code="SELECT 1" language="sql" />);
    await new Promise((r) => setTimeout(r, 300));
    expect(container.querySelector('pre.shiki')).toBeNull();
    expect(screen.getByText('SELECT 1')).toBeInTheDocument();
  });
});
