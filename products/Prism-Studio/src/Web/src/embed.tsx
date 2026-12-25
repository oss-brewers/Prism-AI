// The embedded chat's entry (L10, sections 2 and 12): a bundle of its own that talks only to the public app routes, without the workspace's
// session, and imports nothing from app/ or features/ other than features/chat/conversation (T13.7 writes the conversation).
import { FluentProvider, Spinner, Text, webLightTheme } from '@fluentui/react-components';
import { StrictMode, useEffect, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { initText } from '@/i18n/i18n';

function tokenFromAddress(): string | undefined {
  const token = new URLSearchParams(window.location.search).get('token') ?? window.location.hash.replace(/^#/, '');
  return token === '' ? undefined : token;
}

function Embed() {
  const { t } = useTranslation();
  const token = tokenFromAddress();
  const [name, setName] = useState<string>();
  useEffect(() => {
    if (token === undefined) return;
    const controller = new AbortController();
    api.GET('/api/v1/public/apps/{token}', { params: { path: { token } }, signal: controller.signal })
      .then((r) => setName(r.data?.name))
      .catch(() => undefined);
    return () => controller.abort();
  }, [token]);
  if (token === undefined) return <Text role="alert">{t('embed.noToken')}</Text>;
  return name === undefined ? <Spinner label={t('embed.loading')} /> : <Text as="h1" size={500}>{name}</Text>;
}

async function start(): Promise<void> {
  initText();
  if (import.meta.env.DEV) {
    const { startMockServer } = await import('@/mocks/browser');
    await startMockServer({ described: import.meta.env.MODE === 'mock' });
  }
  const root = document.getElementById('root');
  if (root === null) throw new Error('embed.html has no #root.');
  createRoot(root).render(
    <StrictMode>
      <FluentProvider theme={webLightTheme}>
        <Embed />
      </FluentProvider>
    </StrictMode>,
  );
}

void start();
