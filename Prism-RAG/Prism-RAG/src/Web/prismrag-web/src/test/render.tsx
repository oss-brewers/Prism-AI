import { render, screen, within, type RenderResult } from '@testing-library/react';
import type { ReactElement } from 'react';
import { createMemoryRouter, RouterProvider, type RouteObject } from 'react-router';

import { AppProviders, createQueryClient } from '@/app/AppProviders';

/** Renders a component inside the providers the application gives every page. */
export function renderWithProviders(ui: ReactElement): RenderResult {
  return render(<AppProviders>{ui}</AppProviders>);
}

/** Renders a route table at a path, inside the application's providers, without touching the browser's address bar. */
export function renderRoutes(routes: RouteObject[], path = '/', queryClient = createQueryClient()): RenderResult {
  const router = createMemoryRouter(routes, { initialEntries: [path] });
  return render(
    <AppProviders queryClient={queryClient}>
      <RouterProvider router={router} />
    </AppProviders>,
  );
}

/**
 * Finds the open dialog. The design system's focus manager keeps a dialog hidden from assistive technology until
 * focus enters it, and the test DOM, which lays nothing out, can miss the one move of focus on opening when the
 * machine is busy; so the dialog and its buttons are looked up including hidden ones. The browser journeys check
 * the dialog with the accessibility tree of a real browser.
 */
export async function findDialog() {
  const dialog = await screen.findByRole('dialog', { hidden: true });
  return {
    dialog,
    button: (name: string) => within(dialog).getByRole('button', { name, hidden: true }),
  };
}
