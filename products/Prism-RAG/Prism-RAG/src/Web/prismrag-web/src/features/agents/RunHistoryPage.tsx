import { Dropdown, Field, Option, Spinner, Text, Title2, makeStyles, tokens } from '@fluentui/react-components';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';

import { useRuns, useTrace } from '@/api/agentRuns';
import { useAgent } from '@/api/agents';
import { currentFormat } from '@/i18n/format';

import { TracePanel } from './TracePanel';

const useStyles = makeStyles({
  page: { display: 'grid', gridTemplateColumns: 'minmax(280px, 1fr) 2fr', gap: tokens.spacingHorizontalL },
  column: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  list: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
    margin: 0,
    padding: 0,
    listStyle: 'none',
  },
  item: { display: 'flex', gap: tokens.spacingHorizontalS, flexWrap: 'wrap' },
});

const statuses = ['all', 'running', 'suspended', 'succeeded', 'failed', 'cancelled'] as const;

/** The runs of an agent (FR-AGT-041), filtered by state; a run chosen opens in the trace viewer. */
export function RunHistoryPage() {
  const styles = useStyles();
  const { t } = useTranslation('agents');
  const { agentId = '', runId } = useParams();
  const agent = useAgent(agentId);
  const [status, setStatus] = useState<string>('all');
  const runs = useRuns(agentId, status === 'all' ? undefined : status);
  const trace = useTrace(agentId, runId);

  return (
    <main className={styles.page}>
      <section className={styles.column}>
        <Title2 as="h1">{t('history.title', { name: agent.data?.name ?? '' })}</Title2>
        <Field label={t('history.status')}>
          <Dropdown
            value={t(`history.statuses.${status}` as 'history.statuses.all')}
            selectedOptions={[status]}
            onOptionSelect={(_, data) => {
              setStatus(data.optionValue ?? 'all');
            }}
          >
            {statuses.map((item) => (
              <Option key={item} value={item}>
                {t(`history.statuses.${item}`)}
              </Option>
            ))}
          </Dropdown>
        </Field>
        {runs.isLoading ? <Spinner label={t('history.loading')} /> : null}
        {runs.data?.length === 0 ? <Text>{t('history.none')}</Text> : null}
        <ul className={styles.list} aria-label={t('history.runs')}>
          {(runs.data ?? []).map((run) => (
            <li key={run.id} className={styles.item}>
              <Link to={`/agents/${agentId}/runs/${run.id}`} aria-current={run.id === runId ? 'page' : undefined}>
                {currentFormat().dateTime(run.createdAt)}
              </Link>
              <Text>{t(`history.statuses.${run.status}` as 'history.statuses.all')}</Text>
              <Text>{run.mode}</Text>
            </li>
          ))}
        </ul>
      </section>
      <section className={styles.column} aria-label={t('trace.title')}>
        {runId === undefined ? <Text>{t('history.choose')}</Text> : null}
        {trace.isLoading ? <Spinner label={t('history.loadingTrace')} /> : null}
        {trace.data ? <TracePanel events={[]} trace={trace.data} /> : null}
      </section>
    </main>
  );
}
