// Prompts (design 12, section 6.9): Draft and Improve show a suggestion to accept or discard, and nothing is saved until a version is saved;
// the difference between versions; the variables a text names.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';
import { variablesOf } from './Library';

describe('PromptAssist', () => {
  it('saves nothing until a suggestion is accepted and a version saved', async () => {
    const saved: unknown[] = [];
    server.use(http.post(/\/prompts\/greeting\/versions$/, async ({ request }) => { saved.push(await request.json()); return HttpResponse.json({ number: 3, text: '', variables: [], createdBy: 'me', createdAt: new Date().toISOString() }, { status: 201 }); }));
    const { user } = renderApp('/w/default/catalogue/prompts');
    const card = await screen.findByRole('region', { name: 'Greeting' });
    const text = within(card).getByRole('textbox', { name: 'Text' });
    expect(text).toHaveValue('Hello {{name}}, how can I help with your order today?');
    expect(card).toHaveTextContent('Variables: name');
    await user.click(within(card).getByRole('button', { name: 'Improve' }));
    expect(await within(card).findByText(/Be brief and kind\./)).toBeInTheDocument();
    expect(text).toHaveValue('Hello {{name}}, how can I help with your order today?');
    await user.click(within(card).getByRole('button', { name: 'Discard' }));
    expect(within(card).queryByText(/Be brief and kind\./)).not.toBeInTheDocument();
    await user.click(within(card).getByRole('button', { name: 'Improve' }));
    await user.click(await within(card).findByRole('button', { name: 'Accept' }));
    expect(text).toHaveValue('Hello {{name}}, how can I help with your order today? Be brief and kind.');
    expect(saved).toEqual([]);
    expect(db.list('promptVersions').filter((v) => v.prompt === 'pr_greet')).toHaveLength(2);
    await user.click(within(card).getByRole('button', { name: 'Save as a new version' }));
    await waitFor(() => expect(saved).toEqual([{ text: 'Hello {{name}}, how can I help with your order today? Be brief and kind.', variables: ['name'] }]));
  });

  it('shows the difference between versions', async () => {
    renderApp('/w/default/catalogue/prompts');
    const difference = await screen.findByRole('region', { name: 'Difference' });
    await waitFor(() => expect(difference).toHaveTextContent('− Hello, how can I help?'));
    expect(difference).toHaveTextContent('+ Hello {{name}}, how can I help with your order today?');
  });

  it('finds the variables a text names', () => {
    expect(variablesOf('Hi {{ name }}, about {{order.id}} and {{name}}')).toEqual(['name', 'order.id']);
  });
});
