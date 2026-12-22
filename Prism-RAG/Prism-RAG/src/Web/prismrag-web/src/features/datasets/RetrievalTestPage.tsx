import {
  Badge,
  Button,
  Card,
  CardHeader,
  Dropdown,
  Field,
  Input,
  Option,
  Spinner,
  Switch,
  Text,
  Title2,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';

import { count } from '@/api/datasets';
import { fieldErrors } from '@/api/hooks';
import { useRetrieval, type RankedChunk, type RetrievalRequest, type RetrievalResponse } from '@/api/retrieval';
import { EmptyState, ErrorState, RetrievalOptions, inputsOf, optionProblems, settingsOf } from '@/components';

import { DatasetNavigation } from './DatasetPages';
import { EvaluationPanel } from './EvaluationPanel';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  row: { display: 'flex', columnGap: tokens.spacingHorizontalM, alignItems: 'end', flexWrap: 'wrap' },
  results: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  text: { whiteSpace: 'pre-wrap' },
  mark: { backgroundColor: tokens.colorPaletteYellowBackground2, color: 'inherit' },
  scores: { display: 'flex', columnGap: tokens.spacingHorizontalS, flexWrap: 'wrap' },
  trace: { margin: 0, paddingLeft: tokens.spacingHorizontalL },
});

/** How long the page waits after the last change of a control before it retrieves again. */
export const retrievalDebounceMs = 300;

/** The settings the page tunes, with the defaults of design 06 §1.1. */
interface Controls {
  readonly similarityThreshold: number;
  readonly keywordWeight: number;
  readonly rerankCandidates: number;
  readonly topN: number;
  readonly fusion: Fusion;
}

/** The fusion strategies the page offers. */
type Fusion = 'weighted-sum' | 'rrf';

const fusions: readonly Fusion[] = ['weighted-sum', 'rrf'];

const defaults: Controls = {
  similarityThreshold: 0.2,
  keywordWeight: 0.7,
  rerankCandidates: 64,
  topN: 8,
  fusion: 'weighted-sum',
};

/** A value of the controls, or the reason it is out of its range. */
function problems(controls: Controls): Partial<Record<keyof Controls, 'unit' | 'candidates' | 'topN'>> {
  const found: Partial<Record<keyof Controls, 'unit' | 'candidates' | 'topN'>> = {};
  const unit = (value: number) => Number.isFinite(value) && value >= 0 && value <= 1;
  if (!unit(controls.similarityThreshold)) found.similarityThreshold = 'unit';
  if (!unit(controls.keywordWeight)) found.keywordWeight = 'unit';
  if (
    !Number.isInteger(controls.rerankCandidates) ||
    controls.rerankCandidates < 1 ||
    controls.rerankCandidates > 1024
  ) {
    found.rerankCandidates = 'candidates';
  }

  if (!Number.isInteger(controls.topN) || controls.topN < 1 || controls.topN > controls.rerankCandidates)
    found.topN = 'topN';
  return found;
}

/** A value that follows another once it has stayed unchanged for a while. */
function useDebounced<T>(value: T, delay: number): T {
  const [settled, setSettled] = useState(value);
  useEffect(() => {
    const timer = setTimeout(() => {
      setSettled(value);
    }, delay);
    return () => {
      clearTimeout(timer);
    };
  }, [value, delay]);
  return settled;
}

const entities: Readonly<Record<string, string>> = {
  '&amp;': '&',
  '&lt;': '<',
  '&gt;': '>',
  '&quot;': '"',
  '&#39;': "'",
};

/**
 * The parts of a highlighted text: the API marks the matched terms with `<em>` and escapes every other markup
 * character, so the text is split at the marks and each part decoded and rendered as text, never as markup.
 */
export function highlightParts(highlighted: string): readonly { readonly text: string; readonly marked: boolean }[] {
  const parts: { text: string; marked: boolean }[] = [];
  let marked = false;
  for (const piece of highlighted.split(/(<em>|<\/em>)/)) {
    if (piece === '<em>') {
      marked = true;
    } else if (piece === '</em>') {
      marked = false;
    } else if (piece.length > 0) {
      parts.push({ text: piece.replace(/&(amp|lt|gt|quot|#39);/g, (entity) => entities[entity] ?? entity), marked });
    }
  }

  return parts;
}

function Highlighted({ chunk }: { readonly chunk: RankedChunk }) {
  const styles = useStyles();
  if (!chunk.highlightedText) {
    return <Text className={styles.text}>{chunk.text}</Text>;
  }

  return (
    <Text className={styles.text}>
      {highlightParts(chunk.highlightedText).map((part, index) =>
        part.marked ? (
          <mark key={index} className={styles.mark}>
            {part.text}
          </mark>
        ) : (
          <span key={index}>{part.text}</span>
        ),
      )}
    </Text>
  );
}

const score = (value: number | string) => count(value).toFixed(3);

function Result({
  chunk,
  dataset,
  rank,
}: {
  readonly chunk: RankedChunk;
  readonly dataset: string;
  readonly rank: number;
}) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const pages = chunk.pages.map((page) => count(page));
  return (
    <Card aria-label={t('retrieval.result', { rank })}>
      <CardHeader
        header={
          <Link to={`/datasets/${dataset}/documents/${chunk.document}/chunks`}>
            {chunk.documentName || chunk.document}
          </Link>
        }
        {...(pages.length > 0 ? { description: t('retrieval.pages', { pages: pages.join(', ') }) } : {})}
      />
      <div className={styles.scores}>
        <Badge appearance="filled">{t('retrieval.relevance', { value: score(chunk.relevance) })}</Badge>
        <Badge appearance="outline">{t('retrieval.keyword', { value: score(chunk.keywordSimilarity) })}</Badge>
        <Badge appearance="outline">{t('retrieval.vector', { value: score(chunk.semanticSimilarity) })}</Badge>
        <Badge appearance="outline">{t('retrieval.features', { value: score(chunk.featureBoost) })}</Badge>
      </div>
      <Highlighted chunk={chunk} />
    </Card>
  );
}

function Trace({ response }: { readonly response: RetrievalResponse }) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  if (!response.trace) {
    return null;
  }

  return (
    <section aria-label={t('retrieval.trace')}>
      <Title3 as="h2">{t('retrieval.trace')}</Title3>
      <Text>{t('retrieval.analysed', { query: response.trace.query })}</Text>
      <ol className={styles.trace}>
        {response.trace.steps.map((step) => (
          <li key={step.id}>
            {t('retrieval.step', {
              id: step.id,
              order: count(step.order),
              ms: count(step.durationMs).toFixed(1),
              candidates: count(step.candidates),
            })}
            {step.notes.length > 0 ? ` — ${step.notes.join(' ')}` : null}
          </li>
        ))}
      </ol>
    </section>
  );
}

/**
 * Retrieval testing (FR-RET-020): a question over the dataset with every setting of design 06 §1.1 as a control: the
 * threshold, keyword weight, candidates, top N and fusion, and the rerank model, the query steps, the metadata filter,
 * parent expansion, the kinds and highlighting. A change of a control retrieves again once it has settled; each result shows its three scores and
 * feature boost, its highlighted text, its document and pages, and leads to the document's chunks; the trace shows the
 * analysed query and what every step did.
 */
export function RetrievalTestPage() {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const { datasetId = '' } = useParams();
  const [draft, setDraft] = useState('');
  const [question, setQuestion] = useState('');
  const [controls, setControls] = useState<Controls>(defaults);
  const [inputs, setInputs] = useState<Record<keyof Omit<Controls, 'fusion'>, string>>({
    similarityThreshold: String(defaults.similarityThreshold),
    keywordWeight: String(defaults.keywordWeight),
    rerankCandidates: String(defaults.rerankCandidates),
    topN: String(defaults.topN),
  });
  const [withTrace, setWithTrace] = useState(false);
  const [options, setOptions] = useState(inputsOf(undefined));
  const found = problems(controls);
  const valid = Object.keys(found).length === 0 && Object.keys(optionProblems(options)).length === 0;
  const request: RetrievalRequest | undefined =
    question.trim().length > 0 && valid
      ? { question, datasets: [datasetId], settings: { ...controls, ...settingsOf(options) }, includeTrace: withTrace }
      : undefined;
  const settled = useDebounced(request, retrievalDebounceMs);
  const retrieval = useRetrieval(settled);
  const serverErrors = fieldErrors(retrieval.error);

  const number = (name: keyof Omit<Controls, 'fusion'>, label: string, step: string) => {
    const reason = found[name];
    const message = reason ? t(`retrieval.invalid.${reason}`) : serverErrors[name];
    return (
      <Field label={label} {...(message ? { validationMessage: message } : {})}>
        <Input
          type="number"
          step={step}
          value={inputs[name]}
          onChange={(_, data) => {
            setInputs((current) => ({ ...current, [name]: data.value }));
            setControls((current) => ({ ...current, [name]: data.value === '' ? Number.NaN : Number(data.value) }));
          }}
        />
      </Field>
    );
  };

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('retrieval.title')}</Title2>
      <DatasetNavigation dataset={datasetId} />
      <form
        className={styles.row}
        role="search"
        onSubmit={(event) => {
          event.preventDefault();
          setQuestion(draft);
        }}
      >
        <Field label={t('retrieval.question')}>
          <Input
            value={draft}
            onChange={(_, data) => {
              setDraft(data.value);
            }}
          />
        </Field>
        <Button type="submit" appearance="primary">
          {t('retrieval.search')}
        </Button>
      </form>
      <div className={styles.row}>
        {number('similarityThreshold', t('retrieval.threshold'), '0.05')}
        {number('keywordWeight', t('retrieval.keywordWeight'), '0.05')}
        {number('rerankCandidates', t('retrieval.candidates'), '1')}
        {number('topN', t('retrieval.topN'), '1')}
        <Field label={t('retrieval.fusion')}>
          <Dropdown
            value={t(`retrieval.fusions.${controls.fusion}`)}
            selectedOptions={[controls.fusion]}
            onOptionSelect={(_, data) => {
              const chosen = fusions.find((fusion) => fusion === data.optionValue);
              if (chosen) setControls((current) => ({ ...current, fusion: chosen }));
            }}
          >
            <Option value="weighted-sum">{t('retrieval.fusions.weighted-sum')}</Option>
            <Option value="rrf">{t('retrieval.fusions.rrf')}</Option>
          </Dropdown>
        </Field>
        <Switch
          label={t('retrieval.showTrace')}
          checked={withTrace}
          onChange={(_, data) => {
            setWithTrace(data.checked);
          }}
        />
      </div>
      <RetrievalOptions value={options} onChange={setOptions} errors={serverErrors} />
      <EvaluationPanel
        dataset={datasetId}
        question={draft}
        settings={{ ...controls, ...settingsOf(options) }}
        onLoad={(query) => {
          setDraft(query.question);
          setQuestion(query.question);
        }}
      />
      {retrieval.isFetching ? <Spinner label={t('retrieval.searching')} /> : null}
      {retrieval.error ? <ErrorState title={t('retrieval.failed')} error={retrieval.error} /> : null}
      {retrieval.data?.chunks.length === 0 ? (
        <EmptyState title={t('retrieval.empty')}>{t('retrieval.emptyNext')}</EmptyState>
      ) : null}
      {retrieval.data && retrieval.data.chunks.length > 0 ? (
        <section className={styles.results} aria-label={t('retrieval.results')}>
          <Text>{t('retrieval.total', { count: count(retrieval.data.total) })}</Text>
          {retrieval.data.chunks.map((chunk, index) => (
            <Result key={chunk.id} chunk={chunk} dataset={datasetId} rank={index + 1} />
          ))}
        </section>
      ) : null}
      {retrieval.data ? <Trace response={retrieval.data} /> : null}
    </main>
  );
}
