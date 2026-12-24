import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';

import { findAccessibilityViolations } from '@/test/a11y';
import { renderWithProviders } from '@/test/render';

import { ConfirmDialog, CopyField, EmptyState, ErrorState } from './index';
import { SchemaForm, type FormSchema } from './SchemaForm';

const schema: FormSchema = {
  properties: {
    name: { type: 'string', title: 'Name' },
    size: { type: 'integer', title: 'Size', minimum: 1, maximum: 10 },
    enabled: { type: 'boolean', title: 'Enabled' },
    mode: { type: 'string', title: 'Mode', enum: ['fast', 'careful'] },
    apiKey: { type: 'string', title: 'API key', format: 'secret' },
  },
  required: ['name', 'size'],
};

describe('SchemaFormTests', () => {
  it('renders string, number, boolean, enum and secret fields without accessibility violations', async () => {
    const { container } = renderWithProviders(<SchemaForm schema={schema} submitLabel="Save" onSubmit={vi.fn()} />);

    expect(screen.getByRole('textbox', { name: /Name/ })).toBeInTheDocument();
    expect(screen.getByRole('spinbutton', { name: /Size/ })).toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: 'Enabled' })).toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Mode' })).toBeInTheDocument();
    expect(screen.getByLabelText('API key')).toHaveAttribute('type', 'password');
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('refuses to submit while a required field is empty, then emits the model', async () => {
    const submit = vi.fn();
    renderWithProviders(<SchemaForm schema={schema} submitLabel="Save" onSubmit={submit} />);

    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(screen.getAllByText('This field is required.')).toHaveLength(2);
    expect(submit).not.toHaveBeenCalled();

    await userEvent.type(screen.getByRole('textbox', { name: /Name/ }), 'box');
    await userEvent.type(screen.getByRole('spinbutton', { name: /Size/ }), '3');
    await userEvent.click(screen.getByRole('checkbox', { name: 'Enabled' }));
    await userEvent.click(screen.getByRole('combobox', { name: 'Mode' }));
    await userEvent.click(await screen.findByRole('option', { name: 'careful' }));
    await userEvent.type(screen.getByLabelText('API key'), 'sk-1');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    expect(submit).toHaveBeenCalledWith({ name: 'box', size: 3, enabled: true, mode: 'careful', apiKey: 'sk-1' });
  });

  it('keeps a secret write-only: the stored value is never shown back', () => {
    renderWithProviders(
      <SchemaForm
        schema={schema}
        initial={{ name: 'box', apiKey: 'sk-stored' }}
        submitLabel="Save"
        onSubmit={vi.fn()}
      />,
    );

    expect(screen.getByRole('textbox', { name: /Name/ })).toHaveValue('box');
    expect(screen.getByLabelText('API key')).toHaveValue('');
  });

  it('shows the server field errors', () => {
    renderWithProviders(
      <SchemaForm schema={schema} submitLabel="Save" errors={{ size: 'Choose 1 to 10.' }} onSubmit={vi.fn()} />,
    );

    expect(screen.getByText('Choose 1 to 10.')).toBeInTheDocument();
  });
});

describe('SharedComponentsTests', () => {
  it('confirm dialog confirms and cancels', async () => {
    const confirm = vi.fn();
    const cancel = vi.fn();
    renderWithProviders(
      <ConfirmDialog
        open
        title="Delete"
        message="It cannot be undone."
        confirmLabel="Delete"
        onConfirm={confirm}
        onCancel={cancel}
      />,
    );

    await userEvent.click(screen.getByRole('button', { name: 'Delete' }));
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));

    expect(confirm).toHaveBeenCalledOnce();
    expect(cancel).toHaveBeenCalledOnce();
  });

  it('copy field copies its value, and the states render their text', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    renderWithProviders(
      <>
        <CopyField label="Key" value="abc" />
        <EmptyState title="Nothing yet" />
        <ErrorState title="Failed" message="It broke." />
      </>,
    );

    await userEvent.click(screen.getByRole('button', { name: 'Copy' }));

    expect(writeText).toHaveBeenCalledWith('abc');
    expect(await screen.findByText('Copied')).toBeInTheDocument();
    expect(screen.getByText('Nothing yet')).toBeInTheDocument();
    expect(screen.getByText('It broke.')).toBeInTheDocument();
  });
});
