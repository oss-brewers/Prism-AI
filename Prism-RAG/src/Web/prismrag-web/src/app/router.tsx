import { createBrowserRouter, type RouteObject } from 'react-router';

import { HomePage } from './HomePage';

/** The route table. Feature routes are added here as lazy routes, so that only the shell is loaded up front. */
export const routes: RouteObject[] = [{ path: '/', element: <HomePage /> }];

export function createAppRouter() {
  return createBrowserRouter(routes);
}
