// The application's entry (L10, section 2). In development the mock server answers what Studio does not serve yet (`npm run dev`) or
// everything (`npm run dev:mock`); a production build carries no mock server.
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from '@/app/App';
import { initText } from '@/i18n/i18n';
import { RendererProvider, studioRenderer } from '@/ui/styleRenderer';

async function start(): Promise<void> {
  initText();
  // The mock server: in development, and in the optimised build of mode "mock" that the timed browser journey measures. A production
  // build (mode production) leaves it out entirely, which scripts/size.mjs checks.
  if (import.meta.env.DEV || import.meta.env.MODE === 'mock') {
    const { startMockServer } = await import('@/mocks/browser');
    await startMockServer({ described: import.meta.env.MODE === 'mock' });
  }
  const root = document.getElementById('root');
  if (root === null) throw new Error('index.html has no #root.');
  createRoot(root).render(
    <StrictMode>
      <RendererProvider renderer={studioRenderer()} targetDocument={document}>
        <App />
      </RendererProvider>
    </StrictMode>,
  );
}

void start();
