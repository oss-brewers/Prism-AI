// Health (design 12, sections 6.11 and 6.13; design 09, section 2.5): each component reachable or not, at which version, whether this Studio
// supports it, and what a person cannot do while it is unwell; then Studio's own checks. The components' names for people come from the
// deployment's list, which the caller gives as nameOf. Shown the same in Operate and in the operator's Admin area.
import { Button, Caption1, Card, makeStyles, Subtitle2, Text, tokens } from '@fluentui/react-components';
import { ArrowClockwiseRegular, CheckmarkCircleRegular } from '@fluentui/react-icons';
import { useTranslation } from 'react-i18next';
import { formatDateTime, formatRelative } from '@/lib/format';
import { asStatus, StatusBadge } from './StatusBadge';
import { EmptyState, ErrorState, SkeletonRows } from './States';

const useStyles = makeStyles({
  summary: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap', marginBlockEnd: tokens.spacingVerticalM },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  components: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS, marginBlockStart: tokens.spacingVerticalS, marginBlockEnd: tokens.spacingVerticalL },
  checks: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS, marginBlockStart: tokens.spacingVerticalS },
  item: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
});

const checkKeys = {
  provisioning: 'operate.health.check.provisioning',
  'audit-outbox': 'operate.health.check.auditOutbox',
  'artefact-reader': 'operate.health.check.artefactReader',
  scheduler: 'operate.health.check.scheduler',
} as const;

/** The health page's answer, as Studio sends it. */
export interface SystemHealthData {
  status: string;
  checkedAt?: string | undefined;
  components: readonly {
    name: string; status: string; reachable: boolean; supported: boolean;
    version?: string | null | undefined; required?: boolean | undefined; detail?: string | null | undefined; affects?: readonly string[] | undefined;
  }[];
  checks?: readonly { name: string; status: string; summary: string; at?: string | null | undefined }[] | undefined;
}

export interface SystemHealthProps {
  data: SystemHealthData | undefined;
  isLoading: boolean;
  error?: unknown;
  /** Reads health again after a failure. */
  onRetry: () => void;
  /** True while health is being read again. */
  refreshing: boolean;
  /** "Check again": reads health and the components' names again. */
  onRefresh: () => void;
  /** A component's name for people ("Prism Gateway"); its identifier until the deployment's list has arrived. */
  nameOf: (component: string) => string;
  /** The failure of reading the deployment's list, said beneath: health itself still shows. */
  namesError?: unknown;
}

export function SystemHealth({ data, isLoading, error, onRetry, refreshing, onRefresh, nameOf, namesError }: SystemHealthProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  if (error) return <ErrorState error={error} onRetry={onRetry} />;
  if (isLoading || data === undefined) return <SkeletonRows rows={4} label={t('app.loading')} />;
  const checks = data.checks ?? [];
  return (
    <div>
      <div className={styles.summary}>
        {asStatus(data.status) && <StatusBadge status={asStatus(data.status)!} />}
        <Text>{data.status === 'healthy' ? t('operate.health.allWell') : t('operate.health.notAllWell')}</Text>
        {data.checkedAt && <Caption1 className={styles.muted}>{t('operate.health.checkedAt', { when: formatDateTime(data.checkedAt) })}</Caption1>}
        <Button icon={<ArrowClockwiseRegular />} disabled={refreshing} onClick={onRefresh}>{t('operate.health.refresh')}</Button>
      </div>
      <Subtitle2 as="h2">{t('operate.health.components')}</Subtitle2>
      <ul className={styles.components} aria-label={t('operate.health.components')}>
        {data.components.map((c) => (
          <li key={c.name}>
            <Card className={styles.card} role="group" aria-label={nameOf(c.name)}>
              <div className={styles.item}>
                <Text weight="semibold">{nameOf(c.name)}</Text>
                {asStatus(c.status) && <StatusBadge status={asStatus(c.status)!} />}
              </div>
              <Caption1>{[c.reachable ? t('operate.health.reachable') : t('operate.health.unreachable'), c.version ? t('operate.health.version', { version: c.version }) : '', c.supported ? t('operate.health.supported') : t('operate.health.unsupported')].filter(Boolean).join(' · ')}</Caption1>
              {c.detail && <Text>{c.detail}</Text>}
              {c.required === false && <Caption1 className={styles.muted}>{t('operate.health.optional')}</Caption1>}
              {(c.affects ?? []).length > 0 && <Text>{t('operate.health.affects', { what: (c.affects ?? []).join(', ') })}</Text>}
              {c.status === 'healthy' && <Caption1 className={styles.muted}><CheckmarkCircleRegular aria-hidden /> {t('operate.health.ok')}</Caption1>}
            </Card>
          </li>
        ))}
      </ul>
      {data.components.length === 0 && <EmptyState title={t('operate.health.noComponents')} compact />}
      {checks.length > 0 && (
        <>
          <Subtitle2 as="h2">{t('operate.health.checks')}</Subtitle2>
          <ul className={styles.checks} aria-label={t('operate.health.checks')}>
            {checks.map((c) => (
              <li key={c.name} className={styles.item}>
                <span>
                  <Text weight="semibold">{c.name in checkKeys ? t(checkKeys[c.name as keyof typeof checkKeys]) : c.name}</Text>
                  <Caption1 block>{c.summary}{c.at ? ` · ${formatRelative(c.at)}` : ''}</Caption1>
                </span>
                {asStatus(c.status) && <StatusBadge status={asStatus(c.status)!} />}
              </li>
            ))}
          </ul>
        </>
      )}
      {namesError !== undefined && namesError !== null && <ErrorState error={namesError} compact />}
    </div>
  );
}
