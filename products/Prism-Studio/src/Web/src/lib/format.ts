// Numbers, money, sizes, durations and times in the person's locale (design 12, section 10; L10, section 11), with Intl. A time near now is
// relative ("3 minutes ago"); beyond a week it is absolute ("12 Dec 2026, 14:05"). The unit words of a duration come from the catalogue so
// that a translation decides them.
import i18next from 'i18next';

export function locale(): string {
  return i18next.language || 'en-GB';
}

const cache = new Map<string, Intl.NumberFormat | Intl.DateTimeFormat | Intl.RelativeTimeFormat>();

function cached<T extends Intl.NumberFormat | Intl.DateTimeFormat | Intl.RelativeTimeFormat>(key: string, make: () => T): T {
  const k = `${locale()}|${key}`;
  let f = cache.get(k) as T | undefined;
  if (!f) {
    f = make();
    cache.set(k, f);
  }
  return f;
}

export function formatNumber(value: number, options: Intl.NumberFormatOptions = {}): string {
  return cached(`n${JSON.stringify(options)}`, () => new Intl.NumberFormat(locale(), options)).format(value);
}

export function formatCurrency(amount: number, currency: string): string {
  const digits = amount !== 0 && Math.abs(amount) < 0.01 ? 4 : 2;
  return cached(`c${currency}${digits}`, () => new Intl.NumberFormat(locale(), { style: 'currency', currency, maximumFractionDigits: digits })).format(amount);
}

export function formatPercent(fraction: number): string {
  return formatNumber(fraction, { style: 'percent', maximumFractionDigits: 1 });
}

const byteUnits = ['byte', 'kilobyte', 'megabyte', 'gigabyte', 'terabyte'] as const;

export function formatBytes(bytes: number): string {
  let value = bytes;
  let unit = 0;
  while (Math.abs(value) >= 1024 && unit < byteUnits.length - 1) {
    value /= 1024;
    unit += 1;
  }
  return formatNumber(value, { style: 'unit', unit: byteUnits[unit], unitDisplay: 'short', maximumFractionDigits: unit === 0 ? 0 : 1 });
}

/** "2 min 10 s"; at most two units, the largest first. */
export function formatDuration(milliseconds: number): string {
  const t = i18next.t.bind(i18next);
  if (milliseconds < 1000) return t('format.duration.ms', { n: formatNumber(Math.round(milliseconds)) });
  const total = Math.round(milliseconds / 1000);
  const parts: [number, 'h' | 'min' | 's'][] = [[Math.floor(total / 3600), 'h'], [Math.floor((total % 3600) / 60), 'min'], [total % 60, 's']];
  const first = parts.findIndex(([n]) => n > 0);
  return parts.slice(first, first + 2).filter(([n], i) => i === 0 || n > 0)
    .map(([n, unit]) => t(`format.duration.${unit}`, { n: formatNumber(n) })).join(' ');
}

export function formatDateTime(value: Date | string | number): string {
  return cached('dt', () => new Intl.DateTimeFormat(locale(), { day: 'numeric', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit' })).format(new Date(value));
}

export function formatDate(value: Date | string | number): string {
  return cached('d', () => new Intl.DateTimeFormat(locale(), { day: 'numeric', month: 'short', year: 'numeric' })).format(new Date(value));
}

const week = 7 * 24 * 3600 * 1000;
const steps: [Intl.RelativeTimeFormatUnit, number][] = [['second', 60], ['minute', 60], ['hour', 24], ['day', 7]];

/** Relative within a week of now, absolute beyond (design 12, section 10). */
export function formatRelative(value: Date | string | number, now: number = Date.now()): string {
  const at = new Date(value).getTime();
  const diff = at - now;
  if (Math.abs(diff) >= week) return formatDateTime(at);
  const rtf = cached('rt', () => new Intl.RelativeTimeFormat(locale(), { numeric: 'auto' }));
  let amount = diff / 1000;
  for (const [unit, size] of steps) {
    if (Math.abs(amount) < size) return rtf.format(Math.round(amount), unit);
    amount /= size;
  }
  return formatDateTime(at);
}
