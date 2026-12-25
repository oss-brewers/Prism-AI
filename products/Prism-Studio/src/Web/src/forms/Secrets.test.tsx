// Secrets (L10, sections 5 and 12; design 12, section 5.3): after submission, a secret's value is in no store and no cache: not in the form's
// state, not in session or local storage, not in the query cache, not in the page.
import { screen, waitFor } from '@testing-library/react';
import { useEffect } from 'react';
import type { UseFormReturn } from 'react-hook-form';
import { describe, expect, it } from 'vitest';
import { z } from 'zod';
import { keysOf } from '@/lib/storage';
import { expectAccessible } from '@/test/a11y';
import { renderUi } from '@/test/render';
import { TextField } from './fields';
import { SecretField } from './SecretField';
import { StudioFormView } from './StudioFormView';
import { useStudioForm, type SubmitContext } from './useStudioForm';

const secret = 'sk-live-7f3a9c1e5b';
const schema = z.object({ name: z.string().min(1) });
type Values = z.infer<typeof schema>;

function Connection({ onSubmit, expose }: { onSubmit: (v: Values, c: SubmitContext) => Promise<unknown>; expose: (form: UseFormReturn<Values>) => void }) {
  const studio = useStudioForm(schema, { defaultValues: { name: '' }, onSubmit, recoveryKey: 'connection' });
  useEffect(() => expose(studio.form), [expose, studio.form]);
  return (
    <StudioFormView studio={studio} submitLabel="Connect" label="Model connection">
      <TextField<Values> name="name" label="Name" />
      <SecretField name="apiKey" label="API key" isSet={false} />
    </StudioFormView>
  );
}

describe('Secrets', () => {
  it('sends the value once and keeps it nowhere', async () => {
    let form: UseFormReturn<Values> | undefined;
    const sent: string[] = [];
    const { user, client, container } = renderUi(
      <Connection expose={(f) => { form = f; }} onSubmit={(_, c) => { sent.push(c.secrets.apiKey ?? ''); return Promise.resolve(); }} />,
      { route: '/w/default/catalogue/models/new' },
    );
    expect(screen.getByLabelText('Set API key')).toHaveAttribute('type', 'password');
    await expectAccessible();
    await user.type(screen.getByRole('textbox', { name: /^Name/ }), 'OpenAI');
    await user.type(screen.getByLabelText('Set API key'), secret);
    await new Promise((r) => setTimeout(r, 350));
    await user.click(screen.getByRole('button', { name: 'Connect' }));
    await waitFor(() => expect(sent).toEqual([secret]));

    await waitFor(() => expect(screen.getByLabelText('Set API key')).toHaveValue(''));
    expect(JSON.stringify(form!.getValues())).not.toContain(secret);
    for (const kind of ['session', 'local'] as const) {
      const storage = kind === 'session' ? sessionStorage : localStorage;
      for (const key of keysOf(kind)) expect(storage.getItem(key) ?? '').not.toContain(secret);
    }
    expect(JSON.stringify(client.getQueryCache().getAll().map((q) => q.state.data))).not.toContain(secret);
    expect(container.innerHTML).not.toContain(secret);
  });

  it('is cleared after a refused submission too', async () => {
    const { user } = renderUi(
      <Connection expose={() => undefined} onSubmit={() => Promise.reject(new Error('refused'))} />,
      { route: '/w/default/catalogue/models/new' },
    );
    await user.type(screen.getByRole('textbox', { name: /^Name/ }), 'OpenAI');
    await user.type(screen.getByLabelText('Set API key'), secret);
    await user.click(screen.getByRole('button', { name: 'Connect' }));
    expect((await screen.findAllByRole('alert')).length).toBeGreaterThan(0);
    await waitFor(() => expect(screen.getByLabelText('Set API key')).toHaveValue(''));
  });

  it('says Replace when a value is already set, and never shows it', () => {
    renderUi(<StudioFormStub />);
    expect(screen.getByLabelText('Replace API key')).toHaveValue('');
    expect(screen.getByText('A value is set. It is never shown; type a new one to replace it.')).toBeInTheDocument();
  });
});

function StudioFormStub() {
  const studio = useStudioForm(schema, { defaultValues: { name: 'x' }, onSubmit: () => Promise.resolve() });
  return (
    <StudioFormView studio={studio} submitLabel="Save" label="Connection">
      <SecretField name="apiKey" label="API key" isSet />
    </StudioFormView>
  );
}
