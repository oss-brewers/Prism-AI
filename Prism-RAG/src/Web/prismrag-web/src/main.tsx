import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';

import { App } from './app/App';

const container = document.getElementById('root');
if (container === null) {
  throw new Error('The page has no #root element to mount the application in.');
}

createRoot(container).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
