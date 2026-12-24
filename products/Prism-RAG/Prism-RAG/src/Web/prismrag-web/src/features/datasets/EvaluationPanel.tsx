import {
  Button,
  Card,
  Dropdown,
  Field,
  Input,
  Option,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  Textarea,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { messageOf } from '@/api/hooks';
import {
  useCreateEvaluationSet,
  useDeleteSavedQuery,
  useEvaluationComparison,
  useEvaluationRuns,
  useEvaluationSets,
  useRunEvaluation,
  useSaveQuery,
  useSavedQueries,
  type EvaluationCase,
  type RetrievalSettings,
  type SavedQuery,
} from '@/api/retrieval';
import { currentFormat } from '@/i18n/format';

const useStyles = makeStyles({
  panel: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  row: { display: 'flex', columnGap: tokens.spacingHorizontalM, alignItems: 'end', flexWrap: 'wrap' },
  problem: { color: tokens.colorPaletteRedForeground1 },
});

/** The share as a percentage with one decimal. */
export function percent(value: number | string | null | undefined): string {
  return `${(Number(value ?? 0) * 100).toFixed(1)} %`;
}

/**
 * The cases of an evaluation set written one to a line, the question and what retrieval should find for it apart by
 * a bar: `How long is annual leave? | Annual leave is 25 days.`; a line without a bar or without either part is left out.
 */
export function parseCases(text: string): EvaluationCase[] {
  return text
    .split('\n')
    .map((line) => line.split('|'))
    .filter((parts) => parts.length >= 2)
    .map((parts) => ({
      question: (parts[0] ?? '').trim(),
      passages: parts
        .slice(1)
        .map((part) => part.trim())
        .filter(Boolean),
    }))
    .filter((evaluationCase) => evaluationCase.question.length > 0 && evaluationCase.passages.length > 0);
}

/**
 * Retrieval testing beside a single question (FR-RET-021, FR-RET-022): test queries saved with their settings, and
 * evaluation sets run with the page's settings, their history of metrics, and two runs compared case by case.
 */
export function EvaluationPanel({
  dataset,
  question,
  settings,
  onLoad,
}: {
  readonly dataset: string;
  readonly question: string;
  readonly settings: RetrievalSettings;
  readonly onLoad: (query: SavedQuery) => void;
}) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  return (
    <section className={styles.panel} aria-label={t('evaluation.title')}>
      <SavedQueries dataset={dataset} question={question} settings={settings} onLoad={onLoad} />
      <EvaluationSets dataset={dataset} settings={settings} />
    </section>
  );
}

function SavedQueries({
  dataset,
  question,
  settings,
  onLoad,
}: {
  readonly dataset: string;
  readonly question: string;
  readonly settings: RetrievalSettings;
  readonly onLoad: (query: SavedQuery) => void;
}) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const queries = useSavedQueries(dataset);
  const save = useSaveQuery(dataset);
  const remove = useDeleteSavedQuery(dataset);
  const [name, setName] = useState('');
  return (
    <Card>
      <Title3 as="h2">{t('evaluation.savedQueries')}</Title3>
      <form
        className={styles.row}
        onSubmit={(event) => {
          event.preventDefault();
          save.mutate(
            { name, question, settings },
            {
              onSuccess: () => {
                setName('');
              },
            },
          );
        }}
      >
        <Field label={t('evaluation.queryName')}>
          <Input
            value={name}
            onChange={(_, data) => {
              setName(data.value);
            }}
          />
        </Field>
        <Button type="submit" disabled={name.trim().length === 0 || question.trim().length === 0 || save.isPending}>
          {t('evaluation.saveQuery')}
        </Button>
      </form>
      {save.error ? <Text className={styles.problem}>{messageOf(save.error)}</Text> : null}
      <ul aria-label={t('evaluation.savedQueries')}>
        {(queries.data ?? []).map((query) => (
          <li key={query.id}>
            <Text weight="semibold">{query.name}</Text> <Text>{query.question}</Text>{' '}
            <Button
              size="small"
              onClick={() => {
                onLoad(query);
              }}
            >
              {t('evaluation.load')}
            </Button>{' '}
            <Button
              size="small"
              appearance="subtle"
              onClick={() => {
                remove.mutate(query.id);
              }}
            >
              {t('evaluation.delete')}
            </Button>
          </li>
        ))}
      </ul>
    </Card>
  );
}

function EvaluationSets({ dataset, settings }: { readonly dataset: string; readonly settings: RetrievalSettings }) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const sets = useEvaluationSets(dataset);
  const create = useCreateEvaluationSet(dataset);
  const [chosen, setChosen] = useState<string | undefined>(undefined);
  const [name, setName] = useState('');
  const [cases, setCases] = useState('');
  const parsed = parseCases(cases);
  const selected = (sets.data ?? []).find((set) => set.id === chosen);
  return (
    <Card>
      <Title3 as="h2">{t('evaluation.sets')}</Title3>
      <form
        className={styles.panel}
        onSubmit={(event) => {
          event.preventDefault();
          create.mutate(
            { name, cases: parsed },
            {
              onSuccess: (created) => {
                setName('');
                setCases('');
                if (created) setChosen(created.id);
              },
            },
          );
        }}
      >
        <Field label={t('evaluation.setName')}>
          <Input
            value={name}
            onChange={(_, data) => {
              setName(data.value);
            }}
          />
        </Field>
        <Field label={t('evaluation.cases')} hint={t('evaluation.casesHint')}>
          <Textarea
            value={cases}
            resize="vertical"
            onChange={(_, data) => {
              setCases(data.value);
            }}
          />
        </Field>
        <Button type="submit" disabled={name.trim().length === 0 || parsed.length === 0 || create.isPending}>
          {t('evaluation.createSet', { count: parsed.length })}
        </Button>
      </form>
      {create.error ? <Text className={styles.problem}>{messageOf(create.error)}</Text> : null}
      <Field label={t('evaluation.set')}>
        <Dropdown
          value={selected?.name ?? ''}
          selectedOptions={chosen ? [chosen] : []}
          onOptionSelect={(_, data) => {
            setChosen(data.optionValue);
          }}
        >
          {(sets.data ?? []).map((set) => (
            <Option key={set.id} value={set.id}>
              {set.name}
            </Option>
          ))}
        </Dropdown>
      </Field>
      {selected ? <Runs dataset={dataset} set={selected.id} settings={settings} /> : null}
    </Card>
  );
}

function Runs({
  dataset,
  set,
  settings,
}: {
  readonly dataset: string;
  readonly set: string;
  readonly settings: RetrievalSettings;
}) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const runs = useEvaluationRuns(dataset, set);
  const run = useRunEvaluation(dataset, set);
  const [first, setFirst] = useState<string | undefined>(undefined);
  const [other, setOther] = useState<string | undefined>(undefined);
  const history = runs.data ?? [];
  const label = (id: string | undefined) => {
    const found = history.find((entry) => entry.id === id);
    return found ? currentFormat().dateTime(found.ranAt) : '';
  };

  return (
    <div className={styles.panel}>
      <Button
        appearance="primary"
        disabled={run.isPending}
        onClick={() => {
          run.mutate(settings);
        }}
      >
        {t('evaluation.run')}
      </Button>
      {run.error ? <Text className={styles.problem}>{messageOf(run.error)}</Text> : null}
      <Table aria-label={t('evaluation.history')} size="small">
        <TableHeader>
          <TableRow>
            <TableHeaderCell>{t('evaluation.ranAt')}</TableHeaderCell>
            <TableHeaderCell>{t('evaluation.recall')}</TableHeaderCell>
            <TableHeaderCell>{t('evaluation.mrr')}</TableHeaderCell>
            <TableHeaderCell>{t('evaluation.ndcg')}</TableHeaderCell>
          </TableRow>
        </TableHeader>
        <TableBody>
          {history.map((entry) => (
            <TableRow key={entry.id}>
              <TableCell>{currentFormat().dateTime(entry.ranAt)}</TableCell>
              <TableCell>{percent(entry.metrics.recall)}</TableCell>
              <TableCell>{Number(entry.metrics.mrr).toFixed(3)}</TableCell>
              <TableCell>{Number(entry.metrics.ndcg).toFixed(3)}</TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
      {history.length >= 2 ? (
        <div className={styles.row}>
          <Field label={t('evaluation.compareFirst')}>
            <Dropdown
              value={label(first)}
              selectedOptions={first ? [first] : []}
              onOptionSelect={(_, data) => {
                setFirst(data.optionValue);
              }}
            >
              {history.map((entry) => (
                <Option key={entry.id} value={entry.id}>
                  {currentFormat().dateTime(entry.ranAt)}
                </Option>
              ))}
            </Dropdown>
          </Field>
          <Field label={t('evaluation.compareOther')}>
            <Dropdown
              value={label(other)}
              selectedOptions={other ? [other] : []}
              onOptionSelect={(_, data) => {
                setOther(data.optionValue);
              }}
            >
              {history.map((entry) => (
                <Option key={entry.id} value={entry.id}>
                  {currentFormat().dateTime(entry.ranAt)}
                </Option>
              ))}
            </Dropdown>
          </Field>
        </div>
      ) : null}
      <Comparison dataset={dataset} set={set} first={first} other={other} />
    </div>
  );
}

function Comparison({
  dataset,
  set,
  first,
  other,
}: {
  readonly dataset: string;
  readonly set: string;
  readonly first: string | undefined;
  readonly other: string | undefined;
}) {
  const { t } = useTranslation('datasets');
  const comparison = useEvaluationComparison(dataset, set, first, other);
  if (!comparison.data) return null;
  const rank = (value: number | string | null | undefined) =>
    value === null || value === undefined ? '—' : String(value);
  return (
    <Table aria-label={t('evaluation.comparison')} size="small">
      <TableHeader>
        <TableRow>
          <TableHeaderCell>{t('evaluation.question')}</TableHeaderCell>
          <TableHeaderCell>{t('evaluation.firstRank')}</TableHeaderCell>
          <TableHeaderCell>{t('evaluation.otherRank')}</TableHeaderCell>
          <TableHeaderCell>{t('evaluation.delta')}</TableHeaderCell>
        </TableRow>
      </TableHeader>
      <TableBody>
        {comparison.data.cases.map((entry) => (
          <TableRow key={String(entry.case)}>
            <TableCell>{entry.question}</TableCell>
            <TableCell>{rank(entry.baseRank)}</TableCell>
            <TableCell>{rank(entry.otherRank)}</TableCell>
            <TableCell>
              {entry.delta === null ? '—' : Number(entry.delta) > 0 ? `+${String(entry.delta)}` : String(entry.delta)}
            </TableCell>
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );
}
