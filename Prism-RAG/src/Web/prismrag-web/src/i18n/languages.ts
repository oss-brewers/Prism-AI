/**
 * The languages of the interface (FR-ADM-013). English is the source language; the others are translations of its
 * resource files, which `LocalizationCompletenessTests` keeps complete. Arabic is written right to left.
 *
 * The German, French, Spanish and Arabic strings were written by the project, not by native speakers, and await
 * their review (implementation/STATUS.md, WP-9.11).
 */
export const languages = ['en', 'de', 'fr', 'es', 'ar'] as const;

export type Language = (typeof languages)[number];

/**
 * The pseudo-language of the pseudo-localisation build: English with every string bracketed and lengthened, so that
 * a string that is not taken from a resource file, or one put together from pieces, shows on the page.
 */
export const pseudoLanguage = 'en-XA';

/** A language the interface can be shown in: one of the translations, or the pseudo-language. */
export type InterfaceLanguage = Language | typeof pseudoLanguage;

/** The source language, and the one any missing string falls back to. */
export const sourceLanguage: Language = 'en';

/**
 * The language and region choices of the profile: a locale per language, and English in two regions, since the
 * region decides how dates and numbers are written. The profile accepts any known culture; these are the ones offered.
 */
export const profileLocales = ['en-GB', 'en-US', 'de-DE', 'fr-FR', 'es-ES', 'ar'] as const;

const rightToLeft = new Set<string>(['ar', 'he', 'fa', 'ur']);

/** The language of the interface for a locale such as `de-AT`: its language when there is a translation, else English. */
export function languageOf(locale: string | null | undefined): InterfaceLanguage {
  if (!locale) {
    return sourceLanguage;
  }

  if (locale.toLowerCase() === pseudoLanguage.toLowerCase()) {
    return pseudoLanguage;
  }

  const primary = locale.split(/[-_]/)[0]?.toLowerCase() ?? '';
  return (languages as readonly string[]).includes(primary) ? (primary as Language) : sourceLanguage;
}

/** The direction a language is written in. */
export function directionOf(language: string): 'ltr' | 'rtl' {
  return rightToLeft.has(language.split('-')[0]?.toLowerCase() ?? '') ? 'rtl' : 'ltr';
}

/**
 * The locale dates and numbers are written in: the profile's own locale when it is of the interface's language, so
 * that `en-US` writes dates the American way; else the interface's language. The pseudo-language writes them as
 * British English does, with nothing but digits, separators and the 24-hour clock.
 */
export function formattingLocaleOf(language: InterfaceLanguage, profileLocale: string | null | undefined): string {
  if (language === pseudoLanguage) {
    return 'en-GB';
  }

  return profileLocale && languageOf(profileLocale) === language ? profileLocale : language;
}

/**
 * A language's own name for itself, such as "Deutsch", from the browser's `Intl.DisplayNames`, with the region when
 * the locale has one. The name is the language's, not a string of the resource files, so that a person who cannot read
 * the current language still finds their own.
 */
export function nativeNameOf(locale: string): string {
  try {
    const name = new Intl.DisplayNames([locale], { type: 'language' }).of(locale) ?? locale;
    return name.charAt(0).toLocaleUpperCase(locale) + name.slice(1);
  } catch {
    return locale;
  }
}
