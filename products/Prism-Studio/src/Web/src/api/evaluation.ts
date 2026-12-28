// The Operate module's evaluation answers (T11.5) as the screens use them: the generated schema types a count as text or a number; the screens take
// numbers. A run's state is queued, running, passed, failed or cancelled; a case passed or did not, with why in a line.
import type { components } from './schema.gen';

type Schemas = components['schemas'];

export type EvaluationState = 'queued' | 'running' | 'passed' | 'failed' | 'cancelled';

export interface EvaluationSet {
  id: string;
  slug: string;
  name: string;
  design: string;
  cases: number;
  lastRun?: { id: string; version?: number | undefined; state: EvaluationState; passed: number; total: number; at: string } | undefined;
}

export interface EvaluationCaseResult {
  id: string;
  input: string;
  outcome: string;
  passed: boolean;
  output?: string | undefined;
  note?: string | undefined;
  score?: number | undefined;
  run?: string | undefined;
}

export interface EvaluationRun {
  id: string;
  version?: number | undefined;
  draftHash?: string | undefined;
  state: EvaluationState;
  progress: number;
  passed: number;
  failed: number;
  total: number;
  result?: string | undefined;
  startedAt: string;
  cases?: EvaluationCaseResult[] | undefined;
}

export interface EvaluationComparison {
  cases: { id: string; input: string; change: string; from?: boolean | undefined; to?: boolean | undefined }[];
}

const states: readonly EvaluationState[] = ['queued', 'running', 'passed', 'failed', 'cancelled'];

function asState(state: string): EvaluationState {
  return (states as readonly string[]).includes(state) ? (state as EvaluationState) : 'failed';
}

function optionalNumber(value: number | string | null | undefined): number | undefined {
  return value === null || value === undefined ? undefined : Number(value);
}

/** Whether a run has ended: it no longer changes. */
export function hasEnded(state: EvaluationState): boolean {
  return state === 'passed' || state === 'failed' || state === 'cancelled';
}

export function asEvaluationSet(v: Schemas['EvaluationSetView']): EvaluationSet {
  const last = v.lastRun ?? undefined;
  return {
    id: v.id, slug: v.slug, name: v.name, design: v.design, cases: Number(v.cases),
    lastRun: last ? { id: last.id, version: optionalNumber(last.version), state: asState(last.state), passed: Number(last.passed), total: Number(last.total), at: last.at } : undefined,
  };
}

export function asEvaluationRun(v: Schemas['EvaluationRunView']): EvaluationRun {
  return {
    id: v.id, version: optionalNumber(v.version), draftHash: v.draftHash ?? undefined, state: asState(v.state), progress: Number(v.progress),
    passed: Number(v.passed), failed: Number(v.failed), total: Number(v.total), result: v.result ?? undefined, startedAt: v.startedAt,
    cases: v.cases?.map((c) => ({
      id: c.id, input: c.input, outcome: c.outcome, passed: c.passed, output: c.output ?? undefined, note: c.note ?? undefined,
      score: optionalNumber(c.score), run: c.run ?? undefined,
    })),
  };
}

export function asEvaluationComparison(v: Schemas['EvaluationComparisonView']): EvaluationComparison {
  return { cases: v.cases.map((c) => ({ id: c.key, input: c.input, change: c.change, from: c.from ?? undefined, to: c.to ?? undefined })) };
}
