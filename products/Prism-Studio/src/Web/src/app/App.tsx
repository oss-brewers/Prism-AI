// The application's root: providers and, until the shell of T13.2 replaces it, a first page that proves the path from the browser through the
// API client to Studio (or the mock server) and back.
import { FluentProvider, Spinner, Text, Title1, webLightTheme } from '@fluentui/react-components';
import { QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { key, outsideWorkspace } from '@/api/keys';
import { isApiError } from '@/api/problems';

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

function Welcome() {
  const { t } = useTranslation();
  const me = useQuery({
    queryKey: key(outsideWorkspace, 'me'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/me', { signal })).data,
  });
  return (
    <main style={{ padding: 32, display: 'grid', gap: 12 }}>
      <Title1 as="h1">{t('app.name')}</Title1>
      {me.isPending && <Spinner label={t('app.loading')} />}
      {me.isError && <Text role="alert">{t('app.unreachable')}</Text>}
      {me.data && (
        <>
          <Text>{t('app.signedInAs', { name: me.data.name })}</Text>
          <Text weight="semibold">{t('app.workspaces')}</Text>
          <ul>
            {me.data.workspaces.map((w) => <li key={w.id}>{w.name}</li>)}
          </ul>
        </>
      )}
    </main>
  );
}

export function App({ client = createQueryClient() }: { client?: QueryClient }) {
  return (
    <FluentProvider theme={webLightTheme}>
      <QueryClientProvider client={client}>
        <Welcome />
      </QueryClientProvider>
    </FluentProvider>
  );
}
