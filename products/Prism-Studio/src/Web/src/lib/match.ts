// The command palette's matching (design 12, section 5.6): case- and accent-insensitive; a whole-word prefix scores above a prefix inside a
// word, which scores above letters in order. No match is null.

function fold(text: string): string {
  return text.normalize('NFD').replace(/\p{Diacritic}/gu, '').toLowerCase();
}

export function matchScore(query: string, ...texts: readonly string[]): number | null {
  const q = fold(query.trim());
  if (q === '') return 0;
  let best: number | null = null;
  for (const raw of texts) {
    const text = fold(raw);
    let score: number | null = null;
    if (text.startsWith(q)) score = 100 - Math.min(text.length - q.length, 50) / 10;
    else if (new RegExp(`(^|[\\s\\-_./])${q.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}`).test(text)) score = 80;
    else if (text.includes(q)) score = 60;
    else {
      let at = 0;
      for (const ch of q) {
        at = text.indexOf(ch, at);
        if (at < 0) break;
        at += 1;
      }
      if (at > 0) score = 30;
    }
    if (score !== null && (best === null || score > best)) best = score;
  }
  return best;
}
