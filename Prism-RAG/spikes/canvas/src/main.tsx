import { createRoot } from 'react-dom/client';

import { App } from './App';

// No StrictMode: it renders every component twice in development, which would double the render counters.
createRoot(document.getElementById('root')!).render(<App />);
