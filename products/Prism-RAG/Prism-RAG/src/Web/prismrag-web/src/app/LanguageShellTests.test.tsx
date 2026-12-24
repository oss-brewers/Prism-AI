import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it } from 'vitest';

import { createQueryClient } from '@/app/AppProviders';
import { changeLanguage, useFormatSettings } from '@/i18n/i18n';
import { answer, profile, signedIn } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { renderRoutes } from '@/test/render';

import { createRoutes } from './router';

function renderAt(path: string) {
  const queryClient = createQueryClient();
  return renderRoutes(createRoutes(queryClient), path, queryClient);
}

afterEach(async () => {
  await changeLanguage('en');
  window.localStorage.clear();
  useFormatSettings.setState({ locale: 'en', timeZone: undefined });
});

describe('LanguageShellTests', () => {
  it('shows the interface in the language of the profile, with its region and time zone', async () => {
    signedIn(profile({ locale: 'de-AT', timeZone: 'Europe/Vienna' }));

    renderAt('/');

    expect(await screen.findByRole('link', { name: 'Startseite' })).toBeInTheDocument();
    expect(document.documentElement.lang).toBe('de');
    expect(useFormatSettings.getState()).toEqual({ locale: 'de-AT', timeZone: 'Europe/Vienna' });
  });

  it('lays the interface out right to left in Arabic, the design system included', async () => {
    signedIn(profile({ locale: 'ar' }));

    const { container } = renderAt('/');

    expect(await screen.findByRole('navigation', { name: 'التنقل الرئيسي' })).toBeInTheDocument();
    expect(document.documentElement.dir).toBe('rtl');
    expect(container.querySelector('.fui-FluentProvider')).toHaveAttribute('dir', 'rtl');
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('offers each language in its own name on the profile, and saves the choice', async () => {
    signedIn();
    const saved = answer('patch', '/api/v1/me', profile({ locale: 'fr-FR' }));

    renderAt('/profile');

    await userEvent.click(await screen.findByRole('combobox', { name: 'Language and region' }));
    expect(screen.getByRole('option', { name: 'Deutsch (Deutschland)' })).toBeInTheDocument();
    expect(screen.getByRole('option', { name: 'العربية' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('option', { name: 'Français (France)' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    // Polled as long as the other waits of the suite (setup.ts): the default second of expect.poll was too short for the
    // save's request on a loaded machine.
    await expect.poll(() => saved.length, { timeout: 5000 }).toBe(1);
    expect(await saved[0]?.json()).toMatchObject({ locale: 'fr-FR' });
  });

  it('starts every signed-in page with a link that skips to the content, and folds the navigation behind a menu', async () => {
    signedIn();

    renderAt('/');

    const skip = await screen.findByRole('link', { name: 'Skip to the main content' });
    expect(skip).toHaveAttribute('href', '#content');
    expect(document.getElementById('content')).toHaveAttribute('tabindex', '-1');
    // The menu shows on a narrow screen only, which the test DOM does not lay out: it is looked up hidden.
    const menu = screen.getByRole('button', { name: 'Menu', hidden: true });
    expect(menu).toHaveAttribute('aria-expanded', 'false');
    await userEvent.click(menu);
    expect(menu).toHaveAttribute('aria-expanded', 'true');
    await userEvent.click(
      within(screen.getByRole('navigation', { name: 'Main navigation' })).getByRole('link', { name: 'Profile' }),
    );
    expect(await screen.findByRole('heading', { name: 'Profile', level: 1 })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Menu', hidden: true })).toHaveAttribute('aria-expanded', 'false');
  });
});
