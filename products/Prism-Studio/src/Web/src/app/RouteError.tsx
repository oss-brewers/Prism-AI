// The error boundary of each route (L10, section 9): ErrorState with Retry, the shell kept around it; an unexpected error reports its trace
// identifier behind Details.
import { isRouteErrorResponse, useNavigate, useRouteError } from 'react-router';
import { ErrorState } from '@/ui/States';
import { NotFound } from './guards';

export function RouteError() {
  const error = useRouteError();
  const navigate = useNavigate();
  if (isRouteErrorResponse(error) && error.status === 404) return <NotFound />;
  return <ErrorState error={error} onRetry={() => void navigate(0)} />;
}
