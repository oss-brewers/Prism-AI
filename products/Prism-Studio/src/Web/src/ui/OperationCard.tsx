// An operation of minutes (design 12, section 5.5): provisioning a workspace, deleting one. Its steps and their outcomes, followed live; the
// person can leave and find it again from the object. Its state changes are announced politely.
import { Card, CardHeader, makeStyles, ProgressBar, Text, tokens } from '@fluentui/react-components';
import { useTranslation } from 'react-i18next';
import { problemMessages } from '@/lib/problemMessages';
import { StatusBadge, type Status } from './StatusBadge';

export interface OperationStep {
  name: string;
  state: 'queued' | 'running' | 'succeeded' | 'failed' | 'skipped';
}

export interface OperationView {
  state: 'queued' | 'running' | 'succeeded' | 'failed';
  /** 0 to 1, when the operation can say. */
  progress?: number;
  steps?: readonly OperationStep[];
  error?: { code: string; message: string };
}

const stepStatus: Record<OperationStep['state'], Status> = {
  queued: 'queued', running: 'running', succeeded: 'succeeded', failed: 'failed', skipped: 'cancelled',
};

const useStyles = makeStyles({
  card: { maxWidth: '560px' },
  steps: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXS },
  step: { display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: tokens.spacingHorizontalM },
  error: { color: tokens.colorPaletteRedForeground1 },
});

export function OperationCard({ title, operation }: { title: string; operation: OperationView }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const running = operation.state === 'queued' || operation.state === 'running';
  const known = operation.error === undefined ? undefined : problemMessages[operation.error.code];
  return (
    <Card className={styles.card} aria-busy={running}>
      <CardHeader header={<Text weight="semibold">{title}</Text>} action={<StatusBadge status={operation.state} />} />
      <div aria-live="polite">
        {running && (
          <ProgressBar {...(operation.progress === undefined ? {} : { value: operation.progress })} thickness="large"
            aria-label={operation.progress === undefined ? t('operation.working') : t('operation.progress', { percent: Math.round(operation.progress * 100) })} />
        )}
        {operation.error !== undefined && (
          <Text className={styles.error} role="alert">{known ? t(known.text) : operation.error.message}</Text>
        )}
      </div>
      {operation.steps && operation.steps.length > 0 && (
        <ol className={styles.steps} aria-label={t('operation.steps')}>
          {operation.steps.map((s) => (
            <li key={s.name} className={styles.step}>
              <Text>{s.name}</Text>
              <StatusBadge status={stepStatus[s.state]} label={s.state === 'skipped' ? t('operation.skipped') : undefined} />
            </li>
          ))}
        </ol>
      )}
    </Card>
  );
}
