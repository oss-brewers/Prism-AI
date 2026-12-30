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
  designId?: string | undefined;
  solution?: string | undefined;
  cases: number;
  /** The model grader's quality graders: coherence, fluency, relevance. */
  graders: string[];
  /** The share of cases a run must pass, 0 to 1. */
  minPassRate: number;
  agent?: string | undefined;
  createdAt?: string | undefined;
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
    id: v.id, slug: v.slug, name: v.name, design: v.design, designId: v.designId ?? undefined, solution: v.solution ?? undefined, cases: Number(v.cases),
    graders: v.graders ?? [], minPassRate: optionalNumber(v.minPassRate) ?? 1, agent: v.agent ?? undefined, createdAt: v.createdAt ?? undefined,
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

/** The model grader's quality graders a set may ask for (the component's list). */
export const evaluationGraders = ['coherence', 'fluency', 'relevance'] as const;

/** The component's run statuses, as a case's expectation names them. */
export const expectStatuses = ['Pending', 'Running', 'WaitingForApproval', 'WaitingForInput', 'Suspended', 'Completed', 'Failed', 'Cancelled'] as const;

/** The component's end reasons, as a case's expectation names them. */
export const expectEndReasons = [
  'Completed', 'StepLimit', 'TokenBudget', 'CostBudget', 'TimeLimit', 'LoopDetected', 'ModelFailed', 'ToolFailed', 'GuardrailBlocked', 'OutputInvalid',
  'HookVetoed', 'KnowledgeUnavailable', 'QuotaExhausted', 'AgentVersionUnavailable', 'ApprovalExpired', 'HostFailed', 'Cancelled',
] as const;

/** What a case expects of its run: the component's `expect` object. Each part is checked only when it is given; with neither a status nor an end
 *  reason, the run is expected to complete. */
export interface EvaluationExpect {
  status?: string;
  endReason?: string;
  tools?: { called?: string[]; notCalled?: string[]; order?: string[] };
  output?: { equals?: string; contains?: string[]; matches?: string; schema?: Record<string, unknown> };
  citations?: { required?: boolean; sources?: string[] };
  maxCost?: number;
  maxSteps?: number;
  maxTokens?: number;
}

export interface EvaluationTurn {
  role: 'user' | 'assistant' | 'system';
  text: string;
}

/** A case of a set, in the component's form: its identifier within the set, what the user says, the conversation before it and what is expected. */
export interface EvaluationCase {
  id: string;
  key: string;
  input: string;
  history: EvaluationTurn[];
  tags: string[];
  expect?: EvaluationExpect | undefined;
  enabled: boolean;
  sourceRun?: string | undefined;
}

export function asEvaluationCase(v: Schemas['EvaluationCaseView']): EvaluationCase {
  const expect = v.expect !== null && typeof v.expect === 'object' && !Array.isArray(v.expect) ? (v.expect as EvaluationExpect) : undefined;
  return {
    id: v.id, key: v.key, input: v.input, history: (v.history ?? []).map((h) => ({ role: h.role as EvaluationTurn['role'], text: h.text })), tags: v.tags ?? [],
    expect, enabled: v.enabled, sourceRun: v.sourceRun ?? undefined,
  };
}
