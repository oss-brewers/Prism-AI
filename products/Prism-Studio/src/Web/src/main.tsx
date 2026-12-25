// The application's entry (L10, section 2). In development the mock server answers what Studio does not serve yet (`npm run dev`) or
// everything (`npm run dev:mock`); a production build carries no mock server.
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from '@/app/App';
import { initText } from '@/i18n/i18n';

async function start(): Promise<void> {
  initText();
  if (import.meta.env.DEV) {
    const { startMockServer } = await import('@/mocks/browser');
    await startMockServer({ described: import.meta.env.MODE === 'mock' });
  }
  const root = document.getElementById('root');
  if (root === null) throw new Error('index.html has no #root.');
  createRoot(root).render(
    <StrictMode>
      <App />
    </StrictMode>,
  );
}

void start();
