import { screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import { answer, signedIn, profile } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { renderWithProviders } from '@/test/render';

import { StatusPage } from './StatusPage';

describe('ProviderHealthPanelTests', () => {
  it('lists each instance with the state of its circuit, without accessibility violations', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/system/providers', [
      { instance: 'main', state: 'open', since: '2026-11-27T09:00:00Z' },
      { instance: 'local', state: 'half-open', since: '2026-11-27T09:01:00Z' },
      { instance: 'backup', state: 'closed', since: '2026-11-27T09:02:00Z' },
    ]);

    const { container } = renderWithProviders(<StatusPage />);

    expect(await screen.findByRole('cell', { name: 'main' })).toBeInTheDocument();
    expect(screen.getByText('Not called (circuit open)')).toBeInTheDocument();
    expect(screen.getByText('Being probed')).toBeInTheDocument();
    expect(screen.getByText('Answering')).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('says when every provider is answering', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/system/providers', []);

    renderWithProviders(<StatusPage />);

    expect(await screen.findByText('Every model provider is answering.')).toBeInTheDocument();
  });
});
