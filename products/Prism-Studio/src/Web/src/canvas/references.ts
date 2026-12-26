// References in a node's configuration (L03, section 2.1): `{{ root.path[0] | filter:arg }}`. The parser gives each reference with its
// root, path and position, and the errors with theirs; a text that is exactly one reference without a filter is "whole" and keeps its type.

export interface Reference {
  root: string;
  path: string[];
  filters: string[];
  start: number;
  end: number;
  text: string;
}

export interface ParseError {
  start: number;
  message: 'unclosed' | 'empty' | 'badPath' | 'badFilter' | 'unknownFilter';
}

export interface ParsedText {
  references: Reference[];
  errors: ParseError[];
  whole: boolean;
  isTemplate: boolean;
}

/** The filters of the moved list (L03, section 2.5). */
export const knownFilters: ReadonlySet<string> = new Set([
  'upcase', 'downcase', 'capitalize', 'strip', 'truncate', 'default', 'join', 'first', 'last', 'size', 'json', 'date', 'replace', 'split', 'escape', 'url_encode', 'round',
]);

const nodeIdPattern = /^[A-Za-z][A-Za-z0-9_-]*$/;
const namePattern = /^[A-Za-z_][A-Za-z0-9_]*$/;

function parsePath(inner: string): { root: string; path: string[] } | null {
  const tokens = inner.match(/[^.[\]]+|\[\d+\]/g);
  if (!tokens || tokens.length === 0) return null;
  const [root, ...rest] = tokens;
  if (!root || !nodeIdPattern.test(root)) return null;
  // Rebuild to check that nothing was skipped (".." or "a.[0]").
  let rebuilt = root;
  const path: string[] = [];
  for (const token of rest) {
    if (token.startsWith('[')) {
      rebuilt += token;
      path.push(token.slice(1, -1));
    } else {
      if (!namePattern.test(token)) return null;
      rebuilt += `.${token}`;
      path.push(token);
    }
  }
  return rebuilt === inner ? { root, path } : null;
}

export function parseText(text: string): ParsedText {
  const references: Reference[] = [];
  const errors: ParseError[] = [];
  let at = 0;
  let literal = false;
  while (at < text.length) {
    const open = text.indexOf('{{', at);
    if (open < 0) {
      if (at < text.length) literal = true;
      break;
    }
    if (open > at) literal = true;
    const close = text.indexOf('}}', open + 2);
    if (close < 0) {
      errors.push({ start: open, message: 'unclosed' });
      break;
    }
    const raw = text.slice(open + 2, close);
    const [pathPart = '', ...filterParts] = raw.split('|').map((p) => p.trim());
    if (pathPart === '') errors.push({ start: open, message: 'empty' });
    else {
      const parsed = parsePath(pathPart);
      if (!parsed) errors.push({ start: open, message: 'badPath' });
      else {
        const filters = filterParts.map((f) => f.split(':')[0]!.trim());
        for (const f of filters) {
          if (!namePattern.test(f)) errors.push({ start: open, message: 'badFilter' });
          else if (!knownFilters.has(f)) errors.push({ start: open, message: 'unknownFilter' });
        }
        references.push({ ...parsed, filters, start: open, end: close + 2, text: text.slice(open, close + 2) });
      }
    }
    at = close + 2;
  }
  const whole = references.length === 1 && errors.length === 0 && !literal && references[0]!.filters.length === 0 && text.trim() === references[0]!.text;
  return { references, errors, whole, isTemplate: !whole && (references.length > 0 || errors.length > 0) };
}

/** Every string in a configuration, with its JSON pointer. */
export function* stringsOf(value: unknown, pointer = ''): Generator<{ pointer: string; text: string }> {
  if (typeof value === 'string') yield { pointer, text: value };
  else if (Array.isArray(value)) for (const [i, v] of value.entries()) yield* stringsOf(v, `${pointer}/${i}`);
  else if (value !== null && typeof value === 'object') {
    for (const [k, v] of Object.entries(value)) yield* stringsOf(v, `${pointer}/${k.replace(/~/g, '~0').replace(/\//g, '~1')}`);
  }
}

/** The references of a configuration, each with the pointer of the string it is in. */
export function referencesOf(config: Record<string, unknown> | undefined): { pointer: string; reference: Reference }[] {
  const out: { pointer: string; reference: Reference }[] = [];
  for (const { pointer, text } of stringsOf(config ?? {})) {
    if (!text.includes('{{')) continue;
    for (const reference of parseText(text).references) out.push({ pointer, reference });
  }
  return out;
}

/** The keys `sys` offers (L03, section 2.2). */
export const systemKeys: readonly string[] = ['query', 'user_id', 'conversation_turns', 'files', 'history', 'run_id', 'session_id', 'app', 'started_at'];
