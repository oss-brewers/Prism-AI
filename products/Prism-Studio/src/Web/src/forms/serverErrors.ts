// A problem's field errors on the form's fields (L10, section 5; design 12, section 5.3). The server names a field by a dotted path with
// indexes (`routes[0].fallbacks[1].model`); react-hook-form names it with dots only (`routes.0.fallbacks.1.model`). An error whose field the
// form does not have goes to the summary.
import { ApiError } from '@/api/problems';

export interface FieldProblem {
  field: string;
  message: string;
}

export function toFormPath(field: string): string {
  return field.replace(/\[(\d+)\]/g, '.$1').replace(/^\$\.?/, '').replace(/^\./, '');
}

export function fieldProblems(error: unknown): FieldProblem[] {
  if (!(error instanceof ApiError)) return [];
  return (error.problem.errors ?? []).map((e) => ({ field: toFormPath(e.field), message: e.message }));
}

/** Splits field errors into those the form can place and the rest. */
export function placeProblems(problems: readonly FieldProblem[], known: (path: string) => boolean, map: Readonly<Record<string, string>> = {}) {
  const placed: FieldProblem[] = [];
  const unplaced: FieldProblem[] = [];
  for (const p of problems) {
    const field = map[p.field] ?? p.field;
    (known(field) ? placed : unplaced).push({ field, message: p.message });
  }
  return { placed, unplaced };
}
