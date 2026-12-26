// The playground (design 12, section 6.9): one prompt to up to four models, each streaming with its tokens, cost and time; one failing
// leaves the others.
import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { renderApp } from '@/test/render';

describe('Playground', () => {
  it('streams four columns, and one failing leaves the others', async () => {
    const { user } = renderApp('/w/default/catalogue/playground');
    await user.type(await screen.findByRole('textbox', { name: 'Prompt' }), 'Say hello');
    await user.click(screen.getByRole('button', { name: 'Add a model' }));
    await user.click(screen.getByRole('button', { name: 'Add a model' }));
    expect(screen.getByRole('button', { name: 'Add a model' })).toBeDisabled();
    const columns = screen.getAllByRole('region', { name: /^Answer of/ });
    expect(columns).toHaveLength(4);
    // The fourth asks a model that fails.
    const fourth = within(columns[3]!).getByRole('combobox', { name: 'Model' });
    const option = document.createElement('option');
    option.value = 'broken/model';
    option.textContent = 'Broken';
    fourth.appendChild(option);
    await user.selectOptions(fourth, 'broken/model');
    await user.click(screen.getByRole('button', { name: 'Run' }));
    const regions = () => screen.getAllByRole('region', { name: /^Answer of/ });
    await waitFor(() => expect(regions()[0]).toHaveTextContent('Answer from openai/gpt-5-mini.'));
    await waitFor(() => expect(regions()[1]).toHaveTextContent('Answer from openai/gpt-5.'));
    await waitFor(() => expect(regions()[2]).toHaveTextContent('Answer from local/llama-4.'));
    await waitFor(() => expect(within(regions()[3]!).getByRole('alert')).toBeInTheDocument());
    expect(within(regions()[0]!).getByLabelText('Tokens, cost and time')).toHaveTextContent(/24 in, 6 out · £0\.0001 · 640 ms|24 in, 6 out · £0\.0001 · 1 s/);
  });
});
