import { useState } from 'react';
import { RouterProvider } from 'react-router';

import { AppProviders, createQueryClient } from './AppProviders';
import { createAppRouter } from './router';

/** The application: the providers every page relies on, around the router, sharing one server-state cache. */
export function App() {
  const [queryClient] = useState(createQueryClient);
  const [router] = useState(() => createAppRouter(queryClient));

  return (
    <AppProviders queryClient={queryClient}>
      <RouterProvider router={router} />
    </AppProviders>
  );
}
