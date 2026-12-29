import { act, fireEvent, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/api/problems';
import { expectAccessible } from '@/test/a11y';
import { renderUi } from '@/test/render';
import { HoverCard, hoverDelayMs } from './HoverCard';
import { InlineEdit } from './InlineEdit';
import { ActionMenu, ContextMenu, type MenuAction } from './Menus';
import { Button } from './primitives';

describe('InlineEdit', () => {
  it('opens with Enter, saves with Enter and cancels with Escape', async () => {
    const onSave = vi.fn(() => Promise.resolve());
    const { user } = renderUi(<InlineEdit value="Support" label="Name of the solution" onSave={onSave} />);
    const view = screen.getByRole('button', { name: 'Name of the solution: Support. Edit' });
    await expectAccessible();
    view.focus();
    await user.keyboard('{Enter}');
    const input = screen.getByRole('textbox', { name: 'Name of the solution' });
    expect(input).toHaveFocus();
    await user.clear(input);
    await user.keyboard('Support desk{Escape}');
    expect(onSave).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: /Edit$/ }));
    await user.clear(screen.getByRole('textbox'));
    await user.keyboard('Support desk{Enter}');
    expect(onSave).toHaveBeenCalledWith('Support desk');
  });

  it('refuses a value its rule refuses, and shows the server\'s refusal under the field', async () => {
    const onSave = vi.fn(() => Promise.reject(new ApiError({ status: 409, code: 'studio.validation', title: 'Taken', retryable: false })));
    const { user } = renderUi(<InlineEdit value="a" label="Name" onSave={onSave} validate={(v) => (v === '' ? 'A name is needed' : undefined)} />);
    await user.click(screen.getByRole('button'));
    await user.clear(screen.getByRole('textbox'));
    await user.keyboard('{Enter}');
    expect(screen.getByRole('alert')).toHaveTextContent('A name is needed');
    await user.keyboard('b{Enter}');
    expect(await screen.findByRole('alert')).toHaveTextContent('Some fields need your attention.');
    expect(screen.getByRole('textbox')).toHaveValue('b');
  });
});

const actions = (log: string[]): MenuAction[] => [
  { id: 'open', label: 'Open', onSelect: () => log.push('open') },
  { id: 'delete', label: 'Delete', disabled: true, disabledReason: 'Only an administrator can delete it', onSelect: () => log.push('delete') },
];

describe('Menus', () => {
  it('opens the overflow menu with the same actions, a disabled one with its reason', async () => {
    const log: string[] = [];
    const { user } = renderUi(<ActionMenu actions={actions(log)} label="Actions for support-chat" />);
    await user.click(screen.getByRole('button', { name: 'Actions for support-chat' }));
    expect(await screen.findByRole('menuitem', { name: 'Delete' })).toHaveAttribute('aria-disabled', 'true');
    await user.click(screen.getByRole('menuitem', { name: 'Open' }));
    expect(log).toEqual(['open']);
  });

  it('opens on right-click and on Shift+F10', async () => {
    const log: string[] = [];
    const { user } = renderUi(
      <ContextMenu actions={actions(log)}>{(target) => <button type="button" {...target}>support-chat</button>}</ContextMenu>,
    );
    fireEvent.contextMenu(screen.getByRole('button', { name: 'support-chat' }), { clientX: 10, clientY: 10 });
    expect(await screen.findByRole('menu')).toBeInTheDocument();
    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('menu')).not.toBeInTheDocument());
    screen.getByRole('button', { name: 'support-chat' }).focus();
    await user.keyboard('{Shift>}{F10}{/Shift}');
    await user.click(await screen.findByRole('menuitem', { name: 'Open' }));
    expect(log).toEqual(['open']);
  });
});

describe('HoverCard', () => {
  it('shows a summary on hover or focus after 500 ms', () => {
    vi.useFakeTimers();
    try {
      renderUi(<HoverCard content={() => <p>Dana Ilić, owner</p>}><Button>Dana</Button></HoverCard>);
      fireEvent.focus(screen.getByRole('button', { name: 'Dana' }));
      act(() => { vi.advanceTimersByTime(hoverDelayMs - 1); });
      expect(screen.queryByText('Dana Ilić, owner')).not.toBeInTheDocument();
      act(() => { vi.advanceTimersByTime(1); });
      expect(screen.getByText('Dana Ilić, owner')).toBeInTheDocument();
      fireEvent.blur(screen.getByRole('button', { name: 'Dana' }));
      act(() => { vi.advanceTimersByTime(1); });
      expect(screen.queryByText('Dana Ilić, owner')).not.toBeInTheDocument();
    } finally {
      vi.useRealTimers();
    }
  });
});
