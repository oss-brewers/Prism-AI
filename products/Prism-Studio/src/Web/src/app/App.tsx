// The application's root (L10, section 2): the server-state cache, the design system's provider and the router.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { useState } from 'react';
import { createBrowserRouter, RouterProvider } from 'react-router';
import { isApiError } from '@/api/problems';
import { StudioProvider } from '@/ui/StudioProvider';
import { routes } from './router';

export function createQueryClient(): QueryClient {
  return new QueryClient({
    defaultOptions: {
      queries: {
        staleTime: 30_000,
        // A refusal is final; only what Studio marks retryable is tried again (L10, section 3.1).
        retry: (count, error) => count < 3 && (!isApiError(error) || error.problem.retryable),
      },
    },
  });
}

type Router = ReturnType<typeof createBrowserRouter>;

export function App({ client, router }: { client?: QueryClient; router?: Router }) {
  const [queryClient] = useState(() => client ?? createQueryClient());
  const [appRouter] = useState(() => router ?? createBrowserRouter(routes));
  return (
    <QueryClientProvider client={queryClient}>
      <StudioProvider>
        <RouterProvider router={appRouter} />
      </StudioProvider>
    </QueryClientProvider>
  );
}
