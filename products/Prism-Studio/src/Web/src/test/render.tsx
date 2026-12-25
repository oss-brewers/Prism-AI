// Render helpers: a ui/ component inside the providers it expects (the cache, the design system, a router), or the whole application at an
// address, against the mock server.
import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { render, type RenderResult } from '@testing-library/react';
import userEvent, { type UserEvent } from '@testing-library/user-event';
import type { ReactElement } from 'react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { App, createQueryClient } from '@/app/App';
import { routes } from '@/app/router';
import { StudioProvider } from '@/ui/StudioProvider';

export function testQueryClient(): QueryClient {
  const client = createQueryClient();
  client.setDefaultOptions({ queries: { retry: false, staleTime: Infinity }, mutations: { retry: false } });
  return client;
}

type MemoryRouter = ReturnType<typeof createMemoryRouter>;

export interface Rendered extends RenderResult {
  user: UserEvent;
  router: MemoryRouter;
  client: QueryClient;
}

export function renderUi(ui: ReactElement, { route = '/', client = testQueryClient() }: { route?: string; client?: QueryClient } = {}): Rendered {
  const router = createMemoryRouter([{ path: '*', element: ui }], { initialEntries: [route] });
  const result = render(
    <QueryClientProvider client={client}>
      <StudioProvider>
        <RouterProvider router={router} />
      </StudioProvider>
    </QueryClientProvider>,
  );
  return { ...result, user: userEvent.setup(), router, client };
}

export function renderApp(path = '/w/default', { client = testQueryClient() }: { client?: QueryClient } = {}): Rendered {
  const router = createMemoryRouter(routes, { initialEntries: [path] });
  const result = render(<App client={client} router={router} />);
  return { ...result, user: userEvent.setup(), router, client };
}
