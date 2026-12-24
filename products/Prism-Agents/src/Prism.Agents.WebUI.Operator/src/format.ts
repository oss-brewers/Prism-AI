const integer = new Intl.NumberFormat(undefined, { maximumFractionDigits: 0 });

export function formatInteger(value: number | string | null | undefined): string {
  if (value === null || value === undefined || value === '') return '—';
  const n = typeof value === 'number' ? value : Number(value);
  return Number.isFinite(n) ? integer.format(n) : String(value);
}

/** A cost in its currency; the server never adds currencies together. */
export function formatCost(value: number | null | undefined, currency?: string | null): string {
  if (value === null || value === undefined) return '—';
  if (currency && /^[A-Z]{3}$/.test(currency)) {
    try {
      return new Intl.NumberFormat(undefined, { style: 'currency', currency, maximumFractionDigits: 4, minimumFractionDigits: 2 }).format(value);
    } catch {
      // unknown currency code: fall through
    }
  }
  const text = new Intl.NumberFormat(undefined, { maximumFractionDigits: 4 }).format(value);
  return currency ? `${text} ${currency}` : text;
}

export function formatDateTime(iso: string | null | undefined): string {
  if (!iso) return '—';
  const date = new Date(iso);
  return Number.isNaN(date.getTime()) ? iso : date.toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'medium' });
}

/** How long until (or since) an instant, in words: "in 4 min", "2 h ago". */
export function relativeTo(iso: string | null | undefined, now = Date.now()): string {
  if (!iso) return '';
  const at = new Date(iso).getTime();
  if (Number.isNaN(at)) return '';
  const seconds = Math.round((at - now) / 1000);
  const abs = Math.abs(seconds);
  const text = abs < 60 ? `${abs} s` : abs < 3600 ? `${Math.round(abs / 60)} min` : abs < 172_800 ? `${Math.round(abs / 3600)} h` : `${Math.round(abs / 86_400)} days`;
  return seconds >= 0 ? `in ${text}` : `${text} ago`;
}

export function isPast(iso: string | null | undefined, now = Date.now()): boolean {
  if (!iso) return false;
  const at = new Date(iso).getTime();
  return !Number.isNaN(at) && at <= now;
}

/** A .NET TimeSpan as the server writes it: [d.]hh:mm:ss[.fffffff], in words. */
export function formatDuration(text: string | null | undefined): string {
  if (!text) return '—';
  const match = /^(-)?(?:(\d+)\.)?(\d{1,2}):(\d{2}):(\d{2})(?:\.(\d{1,7}))?$/.exec(text.trim());
  if (!match) return text;
  const [, , days, hours, minutes, seconds, fraction] = match;
  const ms = (Number(days ?? 0) * 86_400 + Number(hours) * 3_600 + Number(minutes) * 60 + Number(seconds)) * 1000 + Number(`0.${fraction ?? '0'}`) * 1000;
  if (ms < 1000) return `${Math.round(ms)} ms`;
  if (ms < 60_000) return `${(ms / 1000).toFixed(ms < 10_000 ? 2 : 1)} s`;
  const total = Math.floor(ms / 60_000);
  return total < 60 ? `${total} min ${Math.round((ms % 60_000) / 1000)} s` : `${Math.floor(total / 60)} h ${total % 60} min`;
}

export function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KiB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MiB`;
}

/** A camel-case name as words: waitingForApproval → waiting for approval. */
export function words(name: string | null | undefined): string {
  if (!name) return '—';
  return name.replace(/([a-z0-9])([A-Z])/g, '$1 $2').toLowerCase();
}

export function prettyJson(value: unknown): string {
  return JSON.stringify(value, null, 2) ?? 'null';
}

/** Saves a blob as a download, as the browser does for a link with `download`. */
export function saveBlob(blob: Blob, fileName: string): void {
  const link = URL.createObjectURL(blob);
  const anchor = document.createElement('a');
  anchor.href = link;
  anchor.download = fileName;
  document.body.append(anchor);
  anchor.click();
  anchor.remove();
  setTimeout(() => URL.revokeObjectURL(link), 1000);
}
