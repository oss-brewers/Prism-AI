import {
  FluentProvider,
  RendererProvider,
  Toaster,
  createDOMRenderer,
  webDarkTheme,
  webLightTheme,
  type GriffelRenderer,
} from '@fluentui/react-components';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import { I18nextProvider } from 'react-i18next';

import { i18n } from '@/i18n/i18n';

import { useTheme } from './theme';

/** The identifier of the application's toaster, for the pages that announce an outcome. */
export const toasterId = 'prismrag-toaster';

/** The placeholder of the entry page's nonce, left in place when the page did not come from the API host. */
const noncePlaceholder = '__CSP_NONCE__';

/**
 * The style renderer of the design system. Its style elements carry the nonce the API host put in the entry page, so
 * that the content security policy, which allows only styles with that nonce, lets them through.
 */
export function createStyleRenderer(target: Document = document): GriffelRenderer {
  const nonce = target.querySelector<HTMLMetaElement>('meta[name="csp-nonce"]')?.content;
  return createDOMRenderer(target, nonce && nonce !== noncePlaceholder ? { styleElementAttributes: { nonce } } : {});
}

/** The server-state cache: a failed query is not retried by default, so that an error shows at once. */
export function createQueryClient(): QueryClient {
  return new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
}

interface AppProvidersProps {
  readonly children: ReactNode;
  readonly queryClient?: QueryClient;
}

/**
 * The providers every page relies on: localisation, the server-state cache, the design system with the theme the
 * user chose, and the toaster. Tests wrap what they render in the same component, so a page sees the same context.
 */
export function AppProviders({ children, queryClient }: AppProvidersProps) {
  const [client] = useState(() => queryClient ?? createQueryClient());
  const [renderer] = useState(() => createStyleRenderer());
  const dark = useTheme((state) => state.dark);

  return (
    <I18nextProvider i18n={i18n}>
      <QueryClientProvider client={client}>
        <RendererProvider renderer={renderer} targetDocument={document}>
          <FluentProvider theme={dark ? webDarkTheme : webLightTheme}>
            {children}
            <Toaster toasterId={toasterId} />
          </FluentProvider>
        </RendererProvider>
      </QueryClientProvider>
    </I18nextProvider>
  );
}
