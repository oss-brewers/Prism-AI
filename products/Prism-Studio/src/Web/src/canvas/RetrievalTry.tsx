// The retrieval test (STU-CTX-7; design 12, section 6.10): a question over a context layer's datasets through the binding's forwarded API,
// the chunks found with their scores, the strategy's trace, and the ranks of two settings compared. Used by the Context area and by the
// context canvas's try pane.
import { useMutation } from '@tanstack/react-query';
import { SearchRegular } from '@fluentui/react-icons';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { contextClient } from '@/api/client';
import type { components } from '@/api/context.gen';
import { formatNumber } from '@/lib/format';
import { Button, Caption1, Field, Input, makeStyles, Text, tokens } from '@/ui/primitives';
import { ErrorState } from '@/ui/States';

type RankedChunk = components['schemas']['RankedChunk'];

const useStyles = makeStyles({
  bar: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap', marginBlockEnd: tokens.spacingVerticalM },
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(280px, 1fr))', alignItems: 'start' },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  item: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
});

export function RetrievalTry({ ws, binding, datasets }: { ws: string; binding: string; datasets: readonly string[] }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const rag = useMemo(() => contextClient(ws, binding), [ws, binding]);
  const [question, setQuestion] = useState('');
  const [weight, setWeight] = useState('0.3');
  const [otherWeight, setOtherWeight] = useState('0.7');
  const search = useMutation({
    mutationFn: async () => (await rag.POST('/api/v1/retrieval', { body: { question, datasets: [...datasets], includeTrace: true, settings: { keywordWeight: Number(weight) } } })).data!,
  });
  const compare = useMutation({
    mutationFn: async () => (await rag.POST('/api/v1/retrieval/comparison', { body: { question, datasets: [...datasets], first: { keywordWeight: Number(weight) }, second: { keywordWeight: Number(otherWeight) } } })).data!,
  });
  return (
    <section className={styles.card} aria-label={t('context.retrieval.title')}>
      <form className={styles.bar} onSubmit={(e) => { e.preventDefault(); if (question.trim()) search.mutate(); }}>
        <Field label={t('context.retrieval.question')} style={{ flexGrow: 1 }}><Input value={question} onChange={(_, d) => setQuestion(d.value)} /></Field>
        <Field label={t('context.retrieval.keywordWeight')}><Input type="number" step="0.1" min={0} max={1} value={weight} onChange={(_, d) => setWeight(d.value)} /></Field>
        <Button type="submit" appearance="primary" icon={<SearchRegular />} disabled={!question.trim() || datasets.length === 0}>{t('context.retrieval.search')}</Button>
      </form>
      {search.error && <ErrorState error={search.error} compact />}
      {search.data && (
        <div className={styles.grid}>
          <ol className={styles.list} aria-label={t('context.retrieval.results')}>
            {search.data.chunks.map((c: RankedChunk) => (
              <li key={c.id}><Text>{c.text}</Text><Caption1 block className={styles.muted}>{t('context.retrieval.chunkLine', { document: c.documentName, pages: (c.pages ?? []).join(', '), score: formatNumber(Number(c.relevance), { maximumFractionDigits: 2 }) })}</Caption1></li>
            ))}
          </ol>
          {search.data.trace && (
            <ol className={styles.list} aria-label={t('context.retrieval.trace')}>
              {search.data.trace.steps.map((s) => <li key={s.id}><Text weight="semibold">{s.id}</Text> <Caption1>{t('context.retrieval.stepLine', { candidates: String(s.candidates), ms: String(s.durationMs) })}{s.notes.length > 0 ? ` · ${s.notes.join('; ')}` : ''}</Caption1></li>)}
            </ol>
          )}
        </div>
      )}
      <div className={styles.bar}>
        <Field label={t('context.retrieval.otherWeight')}><Input type="number" step="0.1" min={0} max={1} value={otherWeight} onChange={(_, d) => setOtherWeight(d.value)} /></Field>
        <Button disabled={!question.trim() || datasets.length === 0 || compare.isPending} onClick={() => compare.mutate()}>{t('context.retrieval.compare')}</Button>
      </div>
      {compare.data && (
        <ol className={styles.list} aria-label={t('context.retrieval.comparison')}>
          {compare.data.chunks.map((c) => (
            <li key={c.chunk} className={styles.item}><Text>{c.text}</Text><Caption1>{t('context.retrieval.ranks', { first: String(c.firstRank ?? '—'), second: String(c.secondRank ?? '—') })}</Caption1></li>
          ))}
        </ol>
      )}
    </section>
  );
}

