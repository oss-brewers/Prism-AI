// What a case expects of its run (T11.5; design 09, section 1.4), in the form of PrismAI.Agents.Evaluation's `expect` object: the run's status or
// why it ends, the tools it must or must not call and in which order, its answer (exactly, containing, matching a pattern or a schema), its
// citations, and limits on its cost, steps and tokens. Each part is checked only when given; with nothing given, the run is expected to complete.
// Used by "Add a case" and "Edit" on a set's page and by "Save as a case" on a run's page.
import { useTranslation } from 'react-i18next';
import { expectEndReasons, expectStatuses, type EvaluationExpect } from '@/api/evaluation';
import { formatNumber } from '@/lib/format';
import { Caption1, Checkbox, Field, Input, makeStyles, Select, Text, Textarea, tokens } from '@/ui/primitives';

const useStyles = makeStyles({
  group: { display: 'grid', gap: tokens.spacingVerticalS },
  pair: { display: 'grid', gap: tokens.spacingHorizontalS, gridTemplateColumns: 'repeat(auto-fit, minmax(160px, 1fr))' },
  muted: { color: tokens.colorNeutralForeground3 },
});

/** The editor's fields as typed. */
export interface ExpectDraft {
  status: string;
  endReason: string;
  toolsCalled: string;
  toolsNotCalled: string;
  toolOrder: string;
  outputEquals: string;
  outputContains: string;
  outputMatches: string;
  outputSchema: string;
  citationsRequired: boolean;
  citedSources: string;
  maxCost: string;
  maxSteps: string;
  maxTokens: string;
}

export const emptyExpect: ExpectDraft = {
  status: '', endReason: '', toolsCalled: '', toolsNotCalled: '', toolOrder: '', outputEquals: '', outputContains: '', outputMatches: '', outputSchema: '',
  citationsRequired: false, citedSources: '', maxCost: '', maxSteps: '', maxTokens: '',
};

type ExpectField = keyof ExpectDraft;

/** An `expect` object as the editor's fields, to change a case that has one: the other way of `toExpect`, for the parts the editor has fields for. */
export function expectDraft(e: EvaluationExpect | undefined): ExpectDraft {
  if (!e) return emptyExpect;
  const text = (n: number | undefined) => (n === undefined ? '' : String(n));
  return {
    status: e.status ?? '', endReason: e.endReason ?? '',
    toolsCalled: (e.tools?.called ?? []).join(', '), toolsNotCalled: (e.tools?.notCalled ?? []).join(', '), toolOrder: (e.tools?.order ?? []).join(', '),
    outputEquals: e.output?.equals ?? '', outputContains: (e.output?.contains ?? []).join('\n'), outputMatches: e.output?.matches ?? '',
    outputSchema: e.output?.schema ? JSON.stringify(e.output.schema, null, 2) : '',
    citationsRequired: e.citations?.required === true, citedSources: (e.citations?.sources ?? []).join(', '),
    maxCost: text(e.maxCost), maxSteps: text(e.maxSteps), maxTokens: text(e.maxTokens),
  };
}

const list = (text: string, separator: RegExp) => text.split(separator).map((s) => s.trim()).filter(Boolean);
const commas = (text: string) => list(text, /,/);

/** The `expect` object the fields make, or what is wrong with them; no object when nothing is given. */
export function toExpect(d: ExpectDraft): { expect?: EvaluationExpect; errors: Partial<Record<ExpectField, 'badPattern' | 'badSchema' | 'badNumber' | 'badWhole'>> } {
  const errors: Partial<Record<ExpectField, 'badPattern' | 'badSchema' | 'badNumber' | 'badWhole'>> = {};
  const expect: EvaluationExpect = {};
  if (d.status) expect.status = d.status;
  if (d.endReason) expect.endReason = d.endReason;
  const tools: NonNullable<EvaluationExpect['tools']> = {};
  if (commas(d.toolsCalled).length) tools.called = commas(d.toolsCalled);
  if (commas(d.toolsNotCalled).length) tools.notCalled = commas(d.toolsNotCalled);
  if (commas(d.toolOrder).length) tools.order = commas(d.toolOrder);
  if (Object.keys(tools).length) expect.tools = tools;
  const output: NonNullable<EvaluationExpect['output']> = {};
  if (d.outputEquals.trim()) output.equals = d.outputEquals.trim();
  if (list(d.outputContains, /\r?\n/).length) output.contains = list(d.outputContains, /\r?\n/);
  if (d.outputMatches.trim()) {
    try {
      new RegExp(d.outputMatches.trim());
      output.matches = d.outputMatches.trim();
    } catch {
      errors.outputMatches = 'badPattern';
    }
  }
  if (d.outputSchema.trim()) {
    try {
      const schema: unknown = JSON.parse(d.outputSchema);
      if (schema === null || typeof schema !== 'object' || Array.isArray(schema)) errors.outputSchema = 'badSchema';
      else output.schema = schema as Record<string, unknown>;
    } catch {
      errors.outputSchema = 'badSchema';
    }
  }
  if (Object.keys(output).length) expect.output = output;
  if (d.citationsRequired || commas(d.citedSources).length) {
    expect.citations = { ...(d.citationsRequired ? { required: true } : {}), ...(commas(d.citedSources).length ? { sources: commas(d.citedSources) } : {}) };
  }
  const number = (field: 'maxCost' | 'maxSteps' | 'maxTokens', whole: boolean) => {
    const text = d[field].trim();
    if (!text) return undefined;
    const n = Number(text);
    if (!Number.isFinite(n) || n < 0 || (whole && !Number.isInteger(n))) {
      errors[field] = whole ? 'badWhole' : 'badNumber';
      return undefined;
    }
    return n;
  };
  const maxCost = number('maxCost', false);
  const maxSteps = number('maxSteps', true);
  const maxTokens = number('maxTokens', true);
  if (maxCost !== undefined) expect.maxCost = maxCost;
  if (maxSteps !== undefined) expect.maxSteps = maxSteps;
  if (maxTokens !== undefined) expect.maxTokens = maxTokens;
  return Object.keys(expect).length ? { expect, errors } : { errors };
}

/** What a case expects, a line for each part, in words. */
export function useDescribeExpect(): (expect: EvaluationExpect | undefined) => string[] {
  const { t } = useTranslation();
  return (e) => {
    if (!e) return [t('operate.eval.expects.completes')];
    const lines: string[] = [];
    if (e.status) lines.push(t('operate.eval.expects.status', { value: (expectStatuses as readonly string[]).includes(e.status) ? t(`operate.eval.status.${e.status as (typeof expectStatuses)[number]}`) : e.status }));
    if (e.endReason) lines.push(t('operate.eval.expects.endReason', { value: (expectEndReasons as readonly string[]).includes(e.endReason) ? t(`operate.eval.endReason.${e.endReason as (typeof expectEndReasons)[number]}`) : e.endReason }));
    if (!e.status && !e.endReason) lines.push(t('operate.eval.expects.completes'));
    if (e.tools?.called?.length) lines.push(t('operate.eval.expects.called', { tools: e.tools.called.join(', ') }));
    if (e.tools?.notCalled?.length) lines.push(t('operate.eval.expects.notCalled', { tools: e.tools.notCalled.join(', ') }));
    if (e.tools?.order?.length) lines.push(t('operate.eval.expects.order', { tools: e.tools.order.join(', ') }));
    if (e.output?.equals !== undefined) lines.push(t('operate.eval.expects.equals', { text: e.output.equals }));
    if (e.output?.contains?.length) lines.push(t('operate.eval.expects.contains', { texts: e.output.contains.map((c) => `“${c}”`).join(', ') }));
    if (e.output?.matches) lines.push(t('operate.eval.expects.matches', { pattern: e.output.matches }));
    if (e.output?.schema) lines.push(t('operate.eval.expects.schema'));
    if (e.citations?.sources?.length) lines.push(t('operate.eval.expects.citesSources', { sources: e.citations.sources.join(', ') }));
    else if (e.citations?.required) lines.push(t('operate.eval.expects.citesAny'));
    if (e.maxCost !== undefined) lines.push(t('operate.eval.expects.maxCost', { value: formatNumber(e.maxCost, { maximumFractionDigits: 4 }) }));
    if (e.maxSteps !== undefined) lines.push(t('operate.eval.expects.maxSteps', { value: formatNumber(e.maxSteps) }));
    if (e.maxTokens !== undefined) lines.push(t('operate.eval.expects.maxTokens', { value: formatNumber(e.maxTokens) }));
    return lines;
  };
}

export interface ExpectEditorProps {
  value: ExpectDraft;
  onChange: (next: ExpectDraft) => void;
  /** Errors of the fields, by field: those toExpect found, in words. */
  errors?: Partial<Record<ExpectField, string>>;
  /** An error the server gave for the whole object. */
  problem?: string | undefined;
}

export function ExpectEditor({ value, onChange, errors = {}, problem }: ExpectEditorProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const set = <K extends ExpectField>(field: K, v: ExpectDraft[K]) => onChange({ ...value, [field]: v });
  const invalid = (field: ExpectField) => (errors[field] ? { validationMessage: errors[field], validationState: 'error' as const } : {});
  return (
    <div className={styles.group} role="group" aria-label={t('operate.eval.expect.title')}>
      <Text weight="semibold">{t('operate.eval.expect.title')}</Text>
      <Caption1 className={styles.muted}>{t('operate.eval.expect.hint')}</Caption1>
      <div className={styles.pair}>
        <Field label={t('operate.eval.expect.status')}>
          <Select value={value.status} onChange={(_, d) => set('status', d.value)}>
            <option value="">{t('operate.eval.expect.any')}</option>
            {expectStatuses.map((s) => <option key={s} value={s}>{t(`operate.eval.status.${s}`)}</option>)}
          </Select>
        </Field>
        <Field label={t('operate.eval.expect.endReason')}>
          <Select value={value.endReason} onChange={(_, d) => set('endReason', d.value)}>
            <option value="">{t('operate.eval.expect.any')}</option>
            {expectEndReasons.map((r) => <option key={r} value={r}>{t(`operate.eval.endReason.${r}`)}</option>)}
          </Select>
        </Field>
      </div>
      <Field label={t('operate.eval.expect.toolsCalled')} hint={t('operate.eval.expect.toolsHint')}>
        <Input value={value.toolsCalled} onChange={(_, d) => set('toolsCalled', d.value)} spellCheck={false} />
      </Field>
      <Field label={t('operate.eval.expect.toolsNotCalled')} hint={t('operate.eval.expect.toolsHint')}>
        <Input value={value.toolsNotCalled} onChange={(_, d) => set('toolsNotCalled', d.value)} spellCheck={false} />
      </Field>
      <Field label={t('operate.eval.expect.toolOrder')} hint={t('operate.eval.expect.toolsHint')}>
        <Input value={value.toolOrder} onChange={(_, d) => set('toolOrder', d.value)} spellCheck={false} />
      </Field>
      <Field label={t('operate.eval.expect.outputEquals')}>
        <Input value={value.outputEquals} onChange={(_, d) => set('outputEquals', d.value)} />
      </Field>
      <Field label={t('operate.eval.expect.outputContains')} hint={t('operate.eval.expect.containsHint')}>
        <Textarea value={value.outputContains} onChange={(_, d) => set('outputContains', d.value)} resize="vertical" />
      </Field>
      <Field label={t('operate.eval.expect.outputMatches')} hint={t('operate.eval.expect.matchesHint')} {...invalid('outputMatches')}>
        <Input value={value.outputMatches} onChange={(_, d) => set('outputMatches', d.value)} spellCheck={false} />
      </Field>
      <Field label={t('operate.eval.expect.outputSchema')} {...invalid('outputSchema')}>
        <Textarea value={value.outputSchema} onChange={(_, d) => set('outputSchema', d.value)} resize="vertical" spellCheck={false} />
      </Field>
      <Checkbox checked={value.citationsRequired} onChange={(_, d) => set('citationsRequired', d.checked === true)} label={t('operate.eval.expect.citationsRequired')} />
      <Field label={t('operate.eval.expect.citedSources')} hint={t('operate.eval.expect.sourcesHint')}>
        <Input value={value.citedSources} onChange={(_, d) => set('citedSources', d.value)} spellCheck={false} />
      </Field>
      <div className={styles.pair}>
        <Field label={t('operate.eval.expect.maxCost')} {...invalid('maxCost')}>
          <Input inputMode="decimal" value={value.maxCost} onChange={(_, d) => set('maxCost', d.value)} />
        </Field>
        <Field label={t('operate.eval.expect.maxSteps')} {...invalid('maxSteps')}>
          <Input inputMode="numeric" value={value.maxSteps} onChange={(_, d) => set('maxSteps', d.value)} />
        </Field>
        <Field label={t('operate.eval.expect.maxTokens')} {...invalid('maxTokens')}>
          <Input inputMode="numeric" value={value.maxTokens} onChange={(_, d) => set('maxTokens', d.value)} />
        </Field>
      </div>
      {problem && <Text role="alert">{problem}</Text>}
    </div>
  );
}

/** The editor's errors in words. */
export function useExpectErrors(): (errors: ReturnType<typeof toExpect>['errors']) => Partial<Record<ExpectField, string>> {
  const { t } = useTranslation();
  return (errors) => Object.fromEntries(Object.entries(errors).map(([field, code]) => [field, t(`operate.eval.expect.error.${code}`)]));
}
