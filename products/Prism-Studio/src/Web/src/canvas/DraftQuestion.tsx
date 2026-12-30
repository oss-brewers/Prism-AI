// A context layer's pinned question (design 12, section 6.4; T10.3): a question asked through the saved draft's retrieval template, or through
// two of its strategies side by side, with what each step did. The question stays while the canvas is open, to be asked again after a change;
// what is unsaved is saved first, since the server tries the saved draft. Prism-RAG keeps nothing of a trial.
import { useMutation } from '@tanstack/react-query';
import { ArrowClockwiseRegular, SearchRegular } from '@fluentui/react-icons';
import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { fieldProblems } from '@/forms/serverErrors';
import { formatDuration } from '@/lib/format';
import { Badge, Button, Caption1, Field, Input, makeStyles, Select, Text, tokens } from '@/ui/primitives';
import { CodeBlock } from '@/ui/CodeBlock';
import { ErrorState } from '@/ui/States';
import { hint } from './catalogue';
import type { DesignService, RetrievalTrials } from './services';
import { useCanvas } from './store';

type Step = RetrievalTrials['trials'][number]['steps'][number];

const useStyles = makeStyles({
  root: { display: 'grid', gap: tokens.spacingVerticalM, padding: tokens.spacingHorizontalM },
  bar: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap' },
  grow: { flexGrow: 1, minWidth: '240px' },
  trials: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(280px, 1fr))', alignItems: 'start' },
  trial: { display: 'grid', gap: tokens.spacingVerticalS, alignContent: 'start' },
  steps: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  step: { display: 'grid', gap: tokens.spacingVerticalXXS },
  stepHead: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  passages: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL },
  muted: { color: tokens.colorNeutralForeground3 },
});

const statusColour: Record<string, 'success' | 'danger' | 'informative'> = { succeeded: 'success', failed: 'danger' };

/** The passages or the answer a step gave, as lines, when its output has that shape; otherwise null, and the output is shown as it came. */
function linesOf(output: unknown): string[] | null {
  if (output === null || typeof output !== 'object') return typeof output === 'string' && output !== '' ? [output] : null;
  const value = output as Record<string, unknown>;
  for (const field of ['chunks', 'passages', 'results', 'items']) {
    const list = value[field];
    if (Array.isArray(list) && list.every((i) => i !== null && typeof i === 'object' && typeof (i as { text?: unknown }).text === 'string')) {
      return list.map((i) => (i as { text: string }).text);
    }
  }
  for (const field of ['text', 'answer']) if (typeof value[field] === 'string') return [value[field]];
  return null;
}

function StepResult({ step }: { step: Step }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const lines = linesOf(step.output);
  const empty = step.output === null || step.output === undefined || (typeof step.output === 'object' && Object.keys(step.output as object).length === 0);
  return (
    <li className={styles.step}>
      <span className={styles.stepHead}>
        <Text weight="semibold">{step.stage}</Text>
        <Badge appearance="tint" color={statusColour[step.status] ?? 'informative'}>{t(`contextCanvas.question.status.${step.status === 'succeeded' || step.status === 'failed' ? step.status : 'skipped'}`)}</Badge>
        {step.durationMs !== undefined && <Caption1 className={styles.muted}>{formatDuration(Number(step.durationMs))}</Caption1>}
      </span>
      {step.error && <Text>{step.error}</Text>}
      {lines ? <ul className={styles.passages}>{lines.map((l, i) => <li key={i}><Text>{l}</Text></li>)}</ul>
        : !empty && <CodeBlock code={JSON.stringify(step.output, null, 2)} language="json" />}
    </li>
  );
}

export function DraftQuestion({ service, prepare, question, onQuestion, compare, onCompare }: {
  service: DesignService;
  /** Saves what is unsaved and gives the saved draft's hash. */
  prepare: () => Promise<string>;
  question: string;
  onQuestion: (question: string) => void;
  /** The strategy tried beside the first, or '' for none. */
  compare: string;
  onCompare: (node: string) => void;
}) {
  const { t } = useTranslation();
  const styles = useStyles();
  const nodes = useCanvas((s) => s.nodes);
  const catalogue = useCanvas((s) => s.catalogue);
  // The draft's retrieval strategies, by the catalogue's hint on each node's type: the lane's other nodes (the answer's settings) are no strategy.
  const retrieval = useMemo(() => nodes.filter((n) => hint(catalogue.get(n.data.node.type), 'strategy') === 'true')
    .map((n) => ({ id: n.id, name: n.data.node.name ?? n.id })), [nodes, catalogue]);
  const nameOf = (id: string) => retrieval.find((n) => n.id === id)?.name ?? id;
  const ask = useMutation({
    mutationFn: async () => {
      await prepare();
      return service.tryRetrieval({ question: question.trim(), ...(compare ? { compare } : {}) });
    },
  });
  const problems = fieldProblems(ask.error);
  const problemOf = (field: string) => problems.find((p) => p.field === field)?.message ?? null;
  const placed = problems.some((p) => p.field === 'question' || p.field === 'compare');
  return (
    <section className={styles.root} aria-label={t('contextCanvas.question.title')}>
      <form className={styles.bar} noValidate onSubmit={(e) => { e.preventDefault(); if (question.trim()) ask.mutate(); }}>
        <Field className={styles.grow} label={t('contextCanvas.question.question')} hint={t('contextCanvas.question.hint')} validationMessage={problemOf('question')}>
          <Input value={question} onChange={(_, d) => onQuestion(d.value)} />
        </Field>
        <Field label={t('contextCanvas.question.compare')} validationMessage={problemOf('compare')}>
          <Select value={compare} onChange={(_, d) => onCompare(d.value)}>
            <option value="">{t('contextCanvas.question.noCompare')}</option>
            {retrieval.map((n) => <option key={n.id} value={n.id}>{n.name}</option>)}
          </Select>
        </Field>
        <Button type="submit" appearance="primary" icon={ask.data ? <ArrowClockwiseRegular /> : <SearchRegular />} disabled={!question.trim() || ask.isPending}>
          {ask.data ? t('contextCanvas.question.again') : t('contextCanvas.question.ask')}
        </Button>
      </form>
      {ask.error !== null && !placed && <ErrorState error={ask.error} compact />}
      {ask.isPending && <Caption1 role="status">{t('contextCanvas.question.asking')}</Caption1>}
      {ask.data && !ask.isPending && (
        <div className={styles.trials}>
          {ask.data.trials.map((trial) => (
            <section key={trial.nodeId} className={styles.trial} aria-label={t('contextCanvas.question.trial', { name: nameOf(trial.nodeId) })}>
              <Text weight="semibold">{nameOf(trial.nodeId)}</Text>
              <Caption1 className={styles.muted}>{t('contextCanvas.question.template', { template: trial.template })}</Caption1>
              <ol className={styles.steps}>{trial.steps.map((step, i) => <StepResult key={`${step.stage}${i}`} step={step} />)}</ol>
            </section>
          ))}
        </div>
      )}
    </section>
  );
}
