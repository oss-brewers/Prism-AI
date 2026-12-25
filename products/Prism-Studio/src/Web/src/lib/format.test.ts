import { describe, expect, it } from 'vitest';
import { formatBytes, formatCurrency, formatDateTime, formatDuration, formatNumber, formatPercent, formatRelative } from './format';
import { matchScore } from './match';

describe('Formatting in the person\'s locale (design 12, section 10)', () => {
  it('writes numbers, money, sizes and shares', () => {
    expect(formatNumber(1240)).toBe('1,240');
    expect(formatCurrency(0.42, 'GBP')).toBe('£0.42');
    expect(formatCurrency(0.0042, 'GBP')).toBe('£0.0042');
    expect(formatBytes(1536)).toBe('1.5 kB');
    expect(formatPercent(0.125)).toBe('12.5%');
  });

  it('writes durations with at most two units', () => {
    expect(formatDuration(420)).toBe('420 ms');
    expect(formatDuration(130_000)).toBe('2 min 10 s');
    expect(formatDuration(3_600_000)).toBe('1 h');
    expect(formatDuration(3_725_000)).toBe('1 h 2 min');
  });

  it('writes times relative near now and absolute beyond a week', () => {
    const now = Date.parse('2026-12-25T12:00:00Z');
    expect(formatRelative(now - 3 * 60_000, now)).toBe('3 minutes ago');
    expect(formatRelative(now + 2 * 3600_000, now)).toBe('in 2 hours');
    expect(formatRelative(now - 86_400_000, now)).toBe('yesterday');
    expect(formatRelative(now - 10 * 86_400_000, now)).toBe(formatDateTime(now - 10 * 86_400_000));
  });
});

describe('Matching in the palette', () => {
  it('ranks a prefix above a word inside, above letters in order, ignoring case and accents', () => {
    const prefix = matchScore('sup', 'Support assistant')!;
    const word = matchScore('ass', 'Support assistant')!;
    const letters = matchScore('spt', 'Support assistant')!;
    expect(prefix).toBeGreaterThan(word);
    expect(word).toBeGreaterThan(letters);
    expect(matchScore('ilic', 'Dana Ilić')).not.toBeNull();
    expect(matchScore('xyz', 'Support')).toBeNull();
  });
});
