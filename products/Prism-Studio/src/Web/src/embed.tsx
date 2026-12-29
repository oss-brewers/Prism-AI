// The embedded chat's entry (L10, sections 2 and 12; design 12, section 6.6): a bundle of its own that talks only to the public app routes
// with its token, without the workspace's session, and imports nothing from app/ or other features: only features/chat/Conversation, a
// search app's page (features/context/SearchPage, T10.6), the design system and the client. The site's colours come with the app; nothing
// of the workspace beyond the app is shown.
import { FluentProvider, RendererProvider, Spinner, Text, webLightTheme, type Theme } from '@fluentui/react-components';
import { lazy, StrictMode, Suspense, useEffect, useMemo, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { studioRenderer } from '@/ui/styleRenderer';
import { useTranslation } from 'react-i18next';
import { api, buildRequest, upload } from '@/api/client';
import type { Attachment } from '@/api/pending';
import { Conversation, type ChatTransport } from '@/features/chat/Conversation';
import type { SearchTransport } from '@/features/context/SearchPage';
import { initText } from '@/i18n/i18n';

// A search app's page, loaded only when the token opens a search app: a chat's embed does not carry it, and the entry stays within its budget.
const SearchPage = lazy(() => import('@/features/context/SearchPage').then((m) => ({ default: m.SearchPage })));

export function tokenFromAddress(location: Pick<Location, 'search' | 'hash'> = window.location): string | undefined {
  const token = new URLSearchParams(location.search).get('token') ?? location.hash.replace(/^#/, '');
  return token === '' ? undefined : token;
}

/** The public routes of one token, and nothing else (EmbedIsolation.test.ts). They carry the visitor's cookie, which the server scopes to this
 *  token's routes (T9.2): the routes read no member's session, and a page framed by another site is not sent Studio's session cookie at all. */
export function publicTransport(token: string): ChatTransport {
  const base = `/api/v1/public/apps/${encodeURIComponent(token)}`;
  return {
    send: (turn, session) => () => buildRequest(`${base}/messages`, {
      method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json', Accept: 'text/event-stream' },
      body: JSON.stringify({ ...turn, ...(session ? { session } : {}) }),
    }),
    upload: (file, onProgress, signal) => upload<Attachment>(`${base}/attachments`, file, onProgress, signal),
  };
}

/** A search app's searches (T10.6), through its token's public route and nothing else. */
export function publicSearchTransport(token: string): SearchTransport {
  const base = `/api/v1/public/apps/${encodeURIComponent(token)}/search`;
  return (query, page) => {
    const params = new URLSearchParams({ q: query });
    if (page > 1) params.set('page', String(page));
    return buildRequest(`${base}?${params.toString()}`, { credentials: 'same-origin', headers: { Accept: 'text/event-stream' } });
  };
}

const hex = /^#[0-9a-fA-F]{6}$/;

/** The site's colour for the brand slots, when it gives a valid one. */
export function siteTheme(colours: Record<string, string> | undefined): Theme {
  const brand = colours?.brand;
  if (!brand || !hex.test(brand)) return webLightTheme;
  return { ...webLightTheme, colorBrandBackground: brand, colorBrandBackgroundHover: brand, colorBrandBackgroundPressed: brand, colorBrandForeground1: brand, colorBrandStroke1: brand, colorCompoundBrandBackground: brand };
}

function Embed({ onTheme }: { onTheme: (theme: Theme) => void }) {
  const { t } = useTranslation();
  const token = tokenFromAddress();
  const [app, setApp] = useState<{ name: string; kind: 'chat' | 'search'; greeting?: string } | null>(null);
  const [failed, setFailed] = useState(false);
  const transport = useMemo(() => (token ? publicTransport(token) : null), [token]);
  const searchTransport = useMemo(() => (token ? publicSearchTransport(token) : null), [token]);
  useEffect(() => {
    if (token === undefined) return undefined;
    const controller = new AbortController();
    api.GET('/api/v1/public/apps/{token}', { params: { path: { token } }, signal: controller.signal, credentials: 'same-origin' })
      .then((r) => {
        if (!r.data) return;
        setApp({ name: r.data.name, kind: r.data.kind === 'search' ? 'search' : 'chat', ...(r.data.greeting ? { greeting: r.data.greeting } : {}) });
        onTheme(siteTheme(r.data.theme ?? undefined));
      })
      .catch(() => { if (!controller.signal.aborted) setFailed(true); });
    return () => controller.abort();
  }, [token, onTheme]);
  if (token === undefined || !transport || !searchTransport) return <Text role="alert">{t('embed.noToken')}</Text>;
  if (failed) return <Text role="alert">{t('embed.unavailable')}</Text>;
  if (app === null) return <Spinner label={t('embed.loading')} />;
  return (
    <main style={{ height: '100vh', display: 'grid', gridTemplateRows: 'auto 1fr' }} aria-label={app.name}>
      <Text as="h1" size={500} weight="semibold" style={{ padding: '12px 16px' }}>{app.name}</Text>
      {app.kind === 'search' ? (
        <Suspense fallback={<Spinner label={t('embed.loading')} />}>
          <SearchPage transport={searchTransport} />
        </Suspense>
      ) : <Conversation transport={transport} greeting={app.greeting} />}
    </main>
  );
}

export function EmbedRoot() {
  const [theme, setTheme] = useState<Theme>(webLightTheme);
  return (
    <FluentProvider theme={theme}>
      <Embed onTheme={setTheme} />
    </FluentProvider>
  );
}

async function start(): Promise<void> {
  initText();
  // The mock server: in development, and in the optimised build of mode "mock" that the timed browser journey measures. A production
  // build (mode production) leaves it out entirely, which scripts/size.mjs checks.
  if (import.meta.env.DEV || import.meta.env.MODE === 'mock') {
    const { startMockServer } = await import('@/mocks/browser');
    await startMockServer({ described: import.meta.env.MODE === 'mock' });
  }
  const root = document.getElementById('root');
  if (root === null) throw new Error('embed.html has no #root.');
  createRoot(root).render(
    <StrictMode>
      <RendererProvider renderer={studioRenderer()} targetDocument={document}>
        <EmbedRoot />
      </RendererProvider>
    </StrictMode>,
  );
}

if (typeof document !== 'undefined' && document.getElementById('root') !== null && !import.meta.env.VITEST) void start();
