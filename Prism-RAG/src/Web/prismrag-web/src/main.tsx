import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';

import { App } from './app/App';
import { changeLanguage, initialLanguage } from './i18n/i18n';

const container = document.getElementById('root');
if (container === null) {
  throw new Error('The page has no #root element to mount the application in.');
}

// The strings of the language the page starts in are fetched before it renders, so that it never shows English first;
// a language that cannot be fetched leaves English, the strings bundled with the shell.
void changeLanguage(initialLanguage())
  .catch(() => undefined)
  .then(() => {
    createRoot(container).render(
      <StrictMode>
        <App />
      </StrictMode>,
    );
  });
