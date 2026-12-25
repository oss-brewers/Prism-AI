import { screen, waitFor, within } from '@testing-library/react';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/api/problems';
import { expectAccessible } from '@/test/a11y';
import { renderUi } from '@/test/render';
import { ConfirmDialog, OneTimeSecretDialog, TypeToConfirmDialog } from './Dialogs';
import { Button } from './primitives';

function Opener({ onConfirm }: { onConfirm: () => Promise<unknown> }) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <Button onClick={() => setOpen(true)}>Revoke</Button>
      <ConfirmDialog open={open} title="Revoke key ci-deploy?" confirmLabel="Revoke key" danger onConfirm={onConfirm} onClose={() => setOpen(false)}>
        <p>The pipeline that uses it will stop working.</p>
      </ConfirmDialog>
    </>
  );
}

describe('ConfirmDialog', () => {
  it('names what will be lost, confirms with a verb, and gives focus back to its opener', async () => {
    const onConfirm = vi.fn(() => Promise.resolve());
    const { user } = renderUi(<Opener onConfirm={onConfirm} />);
    await user.click(screen.getByRole('button', { name: 'Revoke' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Revoke key ci-deploy?' });
    expect(dialog).toHaveTextContent('The pipeline that uses it will stop working.');
    await user.click(await within(dialog).findByRole('button', { name: 'Revoke key' }));
    expect(onConfirm).toHaveBeenCalledOnce();
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    await waitFor(() => expect(screen.getByRole('button', { name: 'Revoke' })).toHaveFocus());
  });

  it('is accessible', async () => {
    const { user } = renderUi(<Opener onConfirm={() => Promise.resolve()} />);
    await user.click(screen.getByRole('button', { name: 'Revoke' }));
    await expectAccessible(await screen.findByRole('alertdialog', { name: 'Revoke key ci-deploy?' }));
  });

  it('keeps the dialog open with the error in words when the act fails', async () => {
    const { user } = renderUi(<Opener onConfirm={() => Promise.reject(new ApiError({ status: 409, code: 'studio.catalogue.in_use', title: 'In use', retryable: false }))} />);
    await user.click(screen.getByRole('button', { name: 'Revoke' }));
    await user.click(await screen.findByRole('button', { name: 'Revoke key' }));
    expect(await screen.findByText("A live version uses this, so it can't be deleted.")).toBeInTheDocument();
    expect(screen.getByRole('alertdialog')).toBeInTheDocument();
  });

  it('cancels without acting', async () => {
    const onConfirm = vi.fn(() => Promise.resolve());
    const { user } = renderUi(<Opener onConfirm={onConfirm} />);
    await user.click(screen.getByRole('button', { name: 'Revoke' }));
    await user.click(await screen.findByRole('button', { name: 'Cancel' }));
    expect(onConfirm).not.toHaveBeenCalled();
  });
});

describe('TypeToConfirmDialog', () => {
  it('confirms only once the name is typed', async () => {
    const onConfirm = vi.fn(() => Promise.resolve());
    const { user } = renderUi(
      <TypeToConfirmDialog open expected="customer-care" title="Delete workspace customer-care?" confirmLabel="Delete workspace" onConfirm={onConfirm} onClose={() => undefined}>
        <p>Every app, run and secret in it is deleted.</p>
      </TypeToConfirmDialog>,
    );
    const confirm = await screen.findByRole('button', { name: 'Delete workspace' });
    expect(confirm).toBeDisabled();
    await user.type(screen.getByLabelText('Type customer-care to confirm'), 'customer-car');
    expect(confirm).toBeDisabled();
    await user.type(screen.getByLabelText('Type customer-care to confirm'), 'e');
    expect(confirm).toBeEnabled();
    await expectAccessible(screen.getByRole('alertdialog'));
    await user.click(confirm);
    expect(onConfirm).toHaveBeenCalledOnce();
  });
});

describe('OneTimeSecretDialog', () => {
  it('shows the value once, copies it, and closes only when the person says they have copied it', async () => {
    const onClose = vi.fn();
    const write = vi.spyOn(navigator.clipboard, 'writeText');
    const { user } = renderUi(<OneTimeSecretDialog open title="Your new key" value="psk_live_123" onClose={onClose} />);
    const dialog = await screen.findByRole('alertdialog', { name: 'Your new key' });
    expect(dialog).toHaveTextContent('You will not see it again.');
    expect(screen.getByLabelText('Value')).toHaveValue('psk_live_123');
    await user.click(await screen.findByRole('button', { name: 'Copy' }));
    expect(write).toHaveBeenCalledWith('psk_live_123');
    const close = screen.getByRole('button', { name: 'Close' });
    expect(close).toBeDisabled();
    await user.keyboard('{Escape}');
    expect(screen.getByRole('alertdialog')).toBeInTheDocument();
    await user.click(screen.getByRole('checkbox', { name: 'I have copied it' }));
    await user.click(close);
    expect(onClose).toHaveBeenCalledOnce();
    await expectAccessible(dialog);
  });
});
