import { screen, waitFor, within } from '@testing-library/react';
import { useNavigate } from 'react-router';
import { describe, expect, it, vi } from 'vitest';
import { z } from 'zod';
import { ApiError } from '@/api/problems';
import { expectAccessible } from '@/test/a11y';
import { renderUi } from '@/test/render';
import { Button } from '@/ui/primitives';
import { TextAreaField, TextField } from './fields';
import { StudioFormView } from './StudioFormView';
import { recoveryPrefix, useStudioForm, type SubmitContext } from './useStudioForm';

const schema = z.object({ name: z.string().min(1, 'A name is needed'), description: z.string().optional() });
type Values = z.infer<typeof schema>;

function NewSolution({ onSubmit }: { onSubmit: (values: Values, context: SubmitContext) => Promise<unknown> }) {
  const studio = useStudioForm(schema, { defaultValues: { name: '', description: '' }, onSubmit, recoveryKey: 'new-solution' });
  const navigate = useNavigate();
  return (
    <>
      <Button onClick={() => void navigate('/w/default/solutions')}>Elsewhere</Button>
      <StudioFormView studio={studio} submitLabel="Create solution" label="New solution">
        <TextField<Values> name="name" label="Name" />
        <TextAreaField<Values> name="description" label="Description" optional help="What the solution is for" />
      </StudioFormView>
    </>
  );
}

const route = '/w/default/solutions/new';

describe('useStudioForm', () => {
  it('labels optional fields, validates on leaving a field, and enables submit when dirty and valid', async () => {
    const { user } = renderUi(<NewSolution onSubmit={() => Promise.resolve()} />, { route });
    expect(screen.getByLabelText('Description (optional)')).toBeInTheDocument();
    const submit = screen.getByRole('button', { name: 'Create solution' });
    expect(submit).toBeDisabled();
    await user.click(screen.getByRole('textbox', { name: /^Name/ }));
    await user.tab();
    expect(await screen.findByText('A name is needed')).toBeInTheDocument();
    await user.type(screen.getByRole('textbox', { name: /^Name/ }), 'Returns');
    await waitFor(() => expect(screen.queryByText('A name is needed')).not.toBeInTheDocument());
    await waitFor(() => expect(submit).toBeEnabled());
    await expectAccessible();
  });

  it('places the server\'s field errors on their fields, focuses the first, and lists the rest in the summary', async () => {
    const onSubmit = vi.fn(() => Promise.reject(new ApiError({
      status: 422, code: 'studio.validation', title: 'Invalid', retryable: false,
      errors: [{ field: 'name', code: 'taken', message: 'That name is taken' }, { field: 'quota.solutions', code: 'over', message: 'The workspace has its 50 solutions' }],
    })));
    const { user } = renderUi(<NewSolution onSubmit={onSubmit} />, { route });
    await user.type(screen.getByRole('textbox', { name: /^Name/ }), 'Support');
    await user.click(screen.getByRole('button', { name: 'Create solution' }));
    expect(await screen.findByText('That name is taken')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('textbox', { name: /^Name/ })).toHaveFocus());
    const summary = screen.getByText('Some fields need your attention.').closest('[role="alert"]')!;
    expect(summary).toHaveTextContent('Some fields need your attention.');
    expect(summary).toHaveTextContent('The workspace has its 50 solutions');
  });

  it('keeps one Idempotency-Key across retries of the same values, and takes a new one for new values', async () => {
    const keys: string[] = [];
    const onSubmit = vi.fn((_: Values, c: SubmitContext) => {
      keys.push(c.idempotencyKey);
      return Promise.reject(new ApiError({ status: 503, code: 'studio.plane.unavailable', title: 'x', retryable: true, details: { component: 'Prism-Agents' } }));
    });
    const { user } = renderUi(<NewSolution onSubmit={onSubmit} />, { route });
    await user.type(screen.getByRole('textbox', { name: /^Name/ }), 'Support');
    await user.click(screen.getByRole('button', { name: 'Create solution' }));
    await screen.findByRole('alert');
    await user.click(screen.getByRole('button', { name: 'Create solution' }));
    await waitFor(() => expect(keys).toHaveLength(2));
    expect(keys[1]).toBe(keys[0]);
    await user.type(screen.getByRole('textbox', { name: /^Name/ }), ' desk');
    await user.click(screen.getByRole('button', { name: 'Create solution' }));
    await waitFor(() => expect(keys).toHaveLength(3));
    expect(keys[2]).not.toBe(keys[0]);
  });

  it('recovers what was typed after a reload, and starts again on request', async () => {
    const first = renderUi(<NewSolution onSubmit={() => Promise.resolve()} />, { route });
    await first.user.type(screen.getByRole('textbox', { name: /^Name/ }), 'Half typed');
    await waitFor(() => expect(sessionStorage.getItem(`${recoveryPrefix}${route}:new-solution`)).toContain('Half typed'));
    first.unmount();

    const { user } = renderUi(<NewSolution onSubmit={() => Promise.resolve()} />, { route });
    expect(await screen.findByText('We kept what you typed last time.')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /^Name/ })).toHaveValue('Half typed');
    await user.click(screen.getByRole('button', { name: 'Start again' }));
    expect(screen.getByRole('textbox', { name: /^Name/ })).toHaveValue('');
    expect(sessionStorage.getItem(`${recoveryPrefix}${route}:new-solution`)).toBeNull();
  });

  it('forgets the recovered values once submitted', async () => {
    const onSubmit = vi.fn(() => Promise.resolve());
    const { user } = renderUi(<NewSolution onSubmit={onSubmit} />, { route });
    await user.type(screen.getByRole('textbox', { name: /^Name/ }), 'Returns');
    await waitFor(() => expect(screen.getByRole('button', { name: 'Create solution' })).toBeEnabled());
    await user.click(screen.getByRole('button', { name: 'Create solution' }));
    await waitFor(() => expect(onSubmit).toHaveBeenCalled());
    await waitFor(() => expect(screen.getByRole('button', { name: 'Create solution' })).toBeDisabled());
    await new Promise((r) => setTimeout(r, 350));
    expect(sessionStorage.getItem(`${recoveryPrefix}${route}:new-solution`)).toBeNull();
  });

  it('asks before leaving a dirty form', async () => {
    const { user, router } = renderUi(<NewSolution onSubmit={() => Promise.resolve()} />, { route });
    await user.type(screen.getByRole('textbox', { name: /^Name/ }), 'Unsaved');
    await user.click(screen.getByRole('button', { name: 'Elsewhere' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Leave without saving?' });
    expect(router.state.location.pathname).toBe(route);
    await user.click(await within(dialog).findByRole('button', { name: 'Leave' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/solutions'));
  });
});
