import { useState } from 'react';
import { RouterProvider } from 'react-router';

import { AppProviders } from './AppProviders';
import { createAppRouter } from './router';

/** The application: the providers every page relies on, around the router. */
export function App() {
  const [router] = useState(createAppRouter);

  return (
    <AppProviders>
      <RouterProvider router={router} />
    </AppProviders>
  );
}
