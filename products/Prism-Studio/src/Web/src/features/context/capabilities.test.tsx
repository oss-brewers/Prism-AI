// The Context area and the capability (design 12, section 6.10; T13.12): without `context` the area is absent, its chunk never requested
// and its settings section gone; an unreachable binding shows its banner.
import { screen, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it, vi } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

const loaded = vi.hoisted(() => ({ context: false }));
vi.mock('@/features/context/ContextArea', async (importOriginal) => {
  loaded.context = true;
  return importOriginal();
});

const withoutContext = () => server.use(http.get(`${testOrigin}/api/v1/workspaces/:ws/catalog/capabilities`, () => HttpResponse.json({ context: false, sandbox: true, bindings: [] })));

describe('capabilities', () => {
  it('leaves the area out without the capability, and never asks for its chunk', async () => {
    withoutContext();
    const { user } = renderApp('/w/default/context');
    expect(await screen.findByRole('heading', { name: "This page doesn't exist" })).toBeInTheDocument();
    expect(within(screen.getByRole('navigation', { name: 'Main navigation' })).queryByRole('link', { name: 'Context' })).not.toBeInTheDocument();
    await user.click(within(screen.getByRole('navigation', { name: 'Main navigation' })).getByRole('link', { name: 'Settings' }));
    expect(await screen.findByRole('tab', { name: 'Policy' })).toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: 'Context bindings' })).not.toBeInTheDocument();
    expect(loaded.context).toBe(false);
  });

  it('shows a banner for a binding that cannot be reached', async () => {
    db.update('context-bindings', 'main', { state: 'unreachable', message: 'It did not answer in 10 seconds.' });
    renderApp('/w/default/context');
    expect(await screen.findByText("Main knowledge can't be reached")).toBeInTheDocument();
    expect(screen.getByText('It did not answer in 10 seconds.')).toBeInTheDocument();
    expect(loaded.context).toBe(true);
  });
});
