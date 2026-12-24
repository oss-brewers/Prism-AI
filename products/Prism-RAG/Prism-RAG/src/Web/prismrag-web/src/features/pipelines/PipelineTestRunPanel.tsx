import { Badge, Button, Text, makeStyles, tokens } from '@fluentui/react-components';
import type { ServerEvent } from '@prismrag/client';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { messageOf } from '@/api/hooks';
import { streamPipelineTest, type PipelineTestEvent, type PipelineTestResult } from '@/api/pipelines';

const useStyles = makeStyles({
  panel: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  list: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    margin: 0,
    padding: 0,
    listStyle: 'none',
  },
  stage: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
    padding: tokens.spacingHorizontalS,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  output: {
    fontFamily: tokens.fontFamilyMonospace,
    fontSize: tokens.fontSizeBase200,
    whiteSpace: 'pre-wrap',
    maxHeight: '320px',
    overflow: 'auto',
    margin: 0,
  },
});

/** Follows a test run; a test gives a scripted stream. */
export type PipelineTestStreamer = (
  pipeline: string,
  sample: File,
  signal: AbortSignal,
) => AsyncIterable<ServerEvent<PipelineTestEvent>>;

type StageStatus = 'running' | 'completed' | 'failed';

/** The output a stage inspector shows: the stage's output as JSON, cut to what a panel holds. */
export function inspect(output: unknown, limit = 20_000): string {
  const text = JSON.stringify(output, null, 2);
  return text.length > limit ? `${text.slice(0, limit)}\n…` : text;
}

/**
 * The test run of a pipeline (FR-ING-031): a sample file is uploaded and run through the draft without touching a
 * dataset; each stage is shown as it begins and ends, and then what it made, for inspecting.
 */
export function PipelineTestRunPanel({
  pipelineId,
  streamer = streamPipelineTest,
}: {
  readonly pipelineId: string;
  readonly streamer?: PipelineTestStreamer;
}) {
  const styles = useStyles();
  const { t } = useTranslation('agents');
  const input = useRef<HTMLInputElement>(null);
  const [sample, setSample] = useState<File | undefined>();
  const [stages, setStages] = useState<readonly { nodeId: string; status: StageStatus }[]>([]);
  const [result, setResult] = useState<PipelineTestResult | undefined>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | undefined>();

  const run = async () => {
    if (!sample) {
      return;
    }

    setBusy(true);
    setStages([]);
    setResult(undefined);
    setError(undefined);
    const mark = (nodeId: string, status: StageStatus) => {
      setStages((current) =>
        current.some((stage) => stage.nodeId === nodeId)
          ? current.map((stage) => (stage.nodeId === nodeId ? { nodeId, status } : stage))
          : [...current, { nodeId, status }],
      );
    };
    try {
      for await (const event of streamer(pipelineId, sample, new AbortController().signal)) {
        const nodeId = event.data.nodeId ?? '';
        if (event.event === 'stage.started') {
          mark(nodeId, 'running');
        } else if (event.event === 'stage.completed') {
          mark(nodeId, 'completed');
        } else if (event.event === 'stage.failed') {
          mark(nodeId, 'failed');
        } else if (event.event === 'test.completed') {
          setResult({
            status: event.data.status ?? 'failed',
            stages: event.data.stages ?? [],
            error: event.data.error ?? null,
          });
        }
      }
    } catch (failure) {
      setError(messageOf(failure));
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className={styles.panel} aria-label={t('pipelineTest.title')}>
      <div className={styles.row}>
        <input
          ref={input}
          type="file"
          aria-label={t('pipelineTest.sample')}
          onChange={(event) => {
            setSample(event.target.files?.[0]);
          }}
        />
        <Button appearance="primary" disabled={!sample || busy} onClick={() => void run()}>
          {t('pipelineTest.run')}
        </Button>
      </div>
      {error ? <Text role="alert">{error}</Text> : null}
      <ul className={styles.list} aria-label={t('pipelineTest.stages')}>
        {stages.map((stage) => {
          const made = result?.stages.find((item) => item.nodeId === stage.nodeId);
          return (
            <li key={stage.nodeId} className={styles.stage} aria-label={stage.nodeId}>
              <div className={styles.row}>
                <Text weight="semibold">
                  {made ? t('pipelineTest.stage', { node: stage.nodeId, stage: made.stage }) : stage.nodeId}
                </Text>
                <Badge
                  color={
                    stage.status === 'failed' ? 'danger' : stage.status === 'completed' ? 'success' : 'informative'
                  }
                >
                  {t(`pipelineTest.status.${stage.status}`)}
                </Badge>
              </div>
              {made ? <pre className={styles.output}>{inspect(made.output)}</pre> : null}
            </li>
          );
        })}
      </ul>
      {result?.status === 'failed' ? <Text role="alert">{result.error ?? t('pipelineTest.failed')}</Text> : null}
      {result?.status === 'succeeded' ? <Text role="status">{t('pipelineTest.succeeded')}</Text> : null}
    </section>
  );
}
