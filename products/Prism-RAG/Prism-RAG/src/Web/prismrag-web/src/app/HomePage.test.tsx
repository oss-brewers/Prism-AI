import { screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import { profile, signedIn } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { renderWithProviders } from '@/test/render';

import { HomePage } from './HomePage';

describe('HomePage', () => {
  it('greets the signed-in user inside the main landmark, without accessibility violations', async () => {
    signedIn(profile({ displayName: 'Sam' }));

    const { container } = renderWithProviders(<HomePage />);

    expect(await screen.findByRole('heading', { level: 1, name: 'Welcome, Sam' })).toBeInTheDocument();
    expect(screen.getByRole('main')).toHaveTextContent('Choose a page');
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });
});
