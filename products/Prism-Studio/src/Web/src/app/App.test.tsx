import { render, screen } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { server, testOrigin } from '@/test/server';
import { App, createQueryClient } from './App';

describe('App', () => {
  it('reaches Studio through the client and shows who is signed in', async () => {
    render(<App client={createQueryClient()} />);
    expect(screen.getByRole('heading', { name: 'Prism AI Studio' })).toBeInTheDocument();
    expect(await screen.findByText('Signed in as Dana Ilić')).toBeInTheDocument();
    expect(screen.getByText('Customer care')).toBeInTheDocument();
  });

  it('says so in words when Studio cannot be reached', async () => {
    server.use(http.get(`${testOrigin}/api/v1/me`, () => HttpResponse.error()));
    const client = createQueryClient();
    client.setDefaultOptions({ queries: { retry: false } });
    render(<App client={client} />);
    expect(await screen.findByRole('alert')).toHaveTextContent('Studio could not be reached');
  });
});
