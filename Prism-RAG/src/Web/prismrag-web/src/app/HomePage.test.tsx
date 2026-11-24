import { screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import { findAccessibilityViolations } from '@/test/a11y';
import { renderWithProviders } from '@/test/render';

import { HomePage } from './HomePage';

describe('HomePage', () => {
  it('shows the product name as the page heading', () => {
    renderWithProviders(<HomePage />);

    expect(screen.getByRole('heading', { level: 1, name: 'Prism-RAG' })).toBeInTheDocument();
  });

  it('renders its content inside the main landmark', () => {
    renderWithProviders(<HomePage />);

    expect(screen.getByRole('main')).toHaveTextContent('The web client is set up.');
  });

  it('has no accessibility violations', async () => {
    const { container } = renderWithProviders(<HomePage />);

    expect(await findAccessibilityViolations(container)).toEqual([]);
  });
});
