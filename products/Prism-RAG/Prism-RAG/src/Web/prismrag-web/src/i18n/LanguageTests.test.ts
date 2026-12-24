import { afterEach, describe, expect, it } from 'vitest';

import { formatterOf } from './format';
import { applyProfile, changeLanguage, i18n, initialLanguage, loadNamespaces, useFormatSettings } from './i18n';
import { directionOf, formattingLocaleOf, languageOf, nativeNameOf, pseudoLanguage } from './languages';

afterEach(async () => {
  await changeLanguage('en');
  window.localStorage.removeItem('prismrag.language');
  useFormatSettings.setState({ locale: 'en', timeZone: undefined });
});

describe('LanguageTests', () => {
  it('shows a locale in its language when there is a translation, and in English otherwise', () => {
    expect(languageOf('de-AT')).toBe('de');
    expect(languageOf('ar')).toBe('ar');
    expect(languageOf('fr_CA')).toBe('fr');
    expect(languageOf('pt-BR')).toBe('en');
    expect(languageOf(undefined)).toBe('en');
    expect(languageOf('en-xa')).toBe(pseudoLanguage);
  });

  it('writes Arabic right to left and the others left to right', () => {
    expect(directionOf('ar')).toBe('rtl');
    expect(directionOf('de')).toBe('ltr');
    expect(directionOf(pseudoLanguage)).toBe('ltr');
  });

  it("formats in the profile's region when it is of the interface's language", () => {
    expect(formattingLocaleOf('en', 'en-US')).toBe('en-US');
    expect(formattingLocaleOf('de', 'en-US')).toBe('de');
    expect(formattingLocaleOf(pseudoLanguage, 'fr-FR')).toBe('en-GB');
  });

  it('names each language in its own words', () => {
    expect(nativeNameOf('de-DE')).toBe('Deutsch (Deutschland)');
    expect(nativeNameOf('ar')).toBe('العربية');
  });

  it('starts in the language the address asks for, then the one this browser showed, then the browser’s', () => {
    expect(initialLanguage({ search: '?token=x&locale=fr' }, { languages: ['de'] })).toBe('fr');
    expect(initialLanguage({ search: '' }, { languages: ['es-MX', 'en'] })).toBe('es');
    window.localStorage.setItem('prismrag.language', 'ar');
    expect(initialLanguage({ search: '' }, { languages: ['es-MX'] })).toBe('ar');
  });

  it('loads a language on demand, with the strings of features loaded later, and marks the document', async () => {
    await changeLanguage('de');

    expect(i18n.t('nav.home')).toBe('Startseite');
    expect(document.documentElement.lang).toBe('de');
    expect(document.documentElement.dir).toBe('ltr');

    await loadNamespaces('admin');
    expect(i18n.hasResourceBundle('de', 'admin')).toBe(true);
    expect(i18n.getResource('de', 'admin', 'settings.title')).not.toBe(
      i18n.getResource('en', 'admin', 'settings.title'),
    );
  });

  it('turns the document right to left for Arabic', async () => {
    await changeLanguage('ar');

    expect(document.documentElement.dir).toBe('rtl');
    expect(i18n.t('nav.home')).not.toBe('Home');
  });

  it('chooses the plural form of the language', async () => {
    await changeLanguage('ar');
    const forms = [0, 1, 2, 5, 11, 100].map((count) => i18n.t('chat:list.datasets', { count }));

    expect(new Set(forms).size).toBe(6);
  });

  it('brackets every string in the pseudo-language and keeps the values inside the brackets', async () => {
    await changeLanguage(pseudoLanguage);

    expect(i18n.t('home.title', { name: 'Omar' })).toBe('⟦Weelcoomee, Omar⟧');
  });

  it("applies the profile's language and time zone, unless this browser shows the pseudo-language", async () => {
    await applyProfile({ locale: 'fr-FR', timeZone: 'Europe/Paris' });
    expect(i18n.language).toBe('fr');
    expect(useFormatSettings.getState()).toEqual({ locale: 'fr-FR', timeZone: 'Europe/Paris' });

    await changeLanguage(pseudoLanguage);
    await applyProfile({ locale: 'de-DE', timeZone: 'UTC' });
    expect(i18n.language).toBe(pseudoLanguage);
  });
});

describe('FormatTests', () => {
  const instant = '2026-12-07T13:05:00Z';

  it('writes dates and times in the locale and time zone given, through Intl', () => {
    const german = formatterOf({ locale: 'de-DE', timeZone: 'Europe/Berlin' });
    const american = formatterOf({ locale: 'en-US', timeZone: 'UTC' });

    expect(german.dateTime(instant)).toBe('07.12.2026, 14:05');
    expect(american.dateTime(instant)).toBe('Dec 7, 2026, 1:05 PM');
    expect(german.time(instant)).toBe('14:05:00');
  });

  it('writes numbers, shares and sizes as the locale does', () => {
    const german = formatterOf({ locale: 'de-DE', timeZone: undefined });

    expect(german.number(1234.5)).toBe('1.234,5');
    expect(german.percent(0.25)).toBe('25 %');
    expect(german.bytes(1536)).toBe('1,5 kB');
    expect(german.bytes(512)).toBe('512 Byte');
  });

  it("leaves the browser's time zone for one it does not know", () => {
    expect(() => formatterOf({ locale: 'en-GB', timeZone: 'Nowhere/Atlantis' }).dateTime(instant)).not.toThrow();
  });
});
