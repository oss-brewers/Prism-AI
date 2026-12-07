import { useMemo } from 'react';

import { useFormatSettings, type FormatSettings } from './i18n';

/** A date and time as the API sends it (an ISO 8601 string), a `Date`, or milliseconds since the epoch. */
export type Instant = string | number | Date;

/** The formatters of one locale and time zone. */
export interface Formatter {
  /** A date and time, such as 7 Dec 2026, 14:05. */
  readonly dateTime: (value: Instant) => string;
  /** A date alone. */
  readonly date: (value: Instant) => string;
  /** A time of day alone, with seconds, as a log line shows it. */
  readonly time: (value: Instant) => string;
  /** A number, with the grouping and decimal separator of the locale. */
  readonly number: (value: number, options?: Intl.NumberFormatOptions) => string;
  /** A share from 0 to 1 as a percentage. */
  readonly percent: (value: number, fractionDigits?: number) => string;
  /** A size in bytes, in the largest unit that keeps it at one or more. */
  readonly bytes: (value: number) => string;
}

const byteUnits = ['byte', 'kilobyte', 'megabyte', 'gigabyte', 'terabyte'] as const;

/** True when the browser knows the time zone; one it does not know leaves the browser's own. */
function isTimeZone(timeZone: string): boolean {
  try {
    new Intl.DateTimeFormat(undefined, { timeZone });
    return true;
  } catch {
    return false;
  }
}

function instantOf(value: Instant): Date {
  return value instanceof Date ? value : new Date(value);
}

/**
 * The formatters of a locale and time zone, all through `Intl` (NFR-UX-006): dates, times and numbers are written as
 * the user's language and region write them, never as the browser's.
 */
export function formatterOf({ locale, timeZone }: FormatSettings): Formatter {
  const zone = timeZone && isTimeZone(timeZone) ? { timeZone } : {};
  const dateTime = new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short', ...zone });
  const date = new Intl.DateTimeFormat(locale, { dateStyle: 'medium', ...zone });
  const time = new Intl.DateTimeFormat(locale, { timeStyle: 'medium', ...zone });
  return {
    dateTime: (value) => dateTime.format(instantOf(value)),
    date: (value) => date.format(instantOf(value)),
    time: (value) => time.format(instantOf(value)),
    number: (value, options) => new Intl.NumberFormat(locale, options).format(value),
    percent: (value, fractionDigits = 0) =>
      new Intl.NumberFormat(locale, { style: 'percent', maximumFractionDigits: fractionDigits }).format(value),
    bytes: (value) => {
      let amount = value;
      let unit = 0;
      while (amount >= 1024 && unit < byteUnits.length - 1) {
        amount /= 1024;
        unit += 1;
      }

      return new Intl.NumberFormat(locale, {
        style: 'unit',
        unit: byteUnits[unit],
        unitDisplay: 'short',
        maximumFractionDigits: unit === 0 ? 0 : 1,
      }).format(amount);
    },
  };
}

/** The formatters of the signed-in user's language, region and time zone; a page re-renders when they change. */
export function useFormat(): Formatter {
  const locale = useFormatSettings((state) => state.locale);
  const timeZone = useFormatSettings((state) => state.timeZone);
  return useMemo(() => formatterOf({ locale, timeZone }), [locale, timeZone]);
}

/** The current formatters, for code outside a component. */
export function currentFormat(): Formatter {
  return formatterOf(useFormatSettings.getState());
}
