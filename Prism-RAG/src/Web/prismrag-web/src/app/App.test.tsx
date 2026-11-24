import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import { renderRoutes } from '@/test/render';

import { App } from './App';
import { routes } from './router';

describe('App', () => {
  it('renders the home page at the root path', async () => {
    render(<App />);

    expect(await screen.findByRole('heading', { level: 1, name: 'Prism-RAG' })).toBeInTheDocument();
  });
});

describe('routes', () => {
  it('serve the home page at /', async () => {
    renderRoutes(routes, '/');

    expect(await screen.findByRole('heading', { level: 1, name: 'Prism-RAG' })).toBeInTheDocument();
  });
});
