import { Badge, Text, Title2, Title3, makeStyles, tokens } from '@fluentui/react-components';
import { useTranslation } from 'react-i18next';

import { messageOf } from '@/api/hooks';
import { useProviderHealth, type ProviderHealth } from '@/api/models';
import { DataGrid, EmptyState, ErrorState } from '@/components';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  section: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
});

const stateLabels = { closed: 'health.closed', open: 'health.open', 'half-open': 'health.half-open' } as const;

function isKnown(state: string): state is keyof typeof stateLabels {
  return state in stateLabels;
}

/**
 * The health of the model provider instances (NFR-AVAIL-006): each one whose circuit has changed state in this host,
 * with its state. A provider that is down degrades the host; it never takes it out of service.
 */
export function ProviderHealthPanel() {
  const { t } = useTranslation('models');
  const styles = useStyles();
  const health = useProviderHealth();
  return (
    <section className={styles.section} aria-labelledby="provider-health">
      <Title3 as="h2" id="provider-health">
        {t('health.providers')}
      </Title3>
      <Text>{t('health.intro')}</Text>
      {health.error ? <ErrorState title={t('health.error')} message={messageOf(health.error)} /> : null}
      {health.data?.length === 0 ? <EmptyState title={t('health.none')} /> : null}
      {(health.data ?? []).length > 0 ? (
        <DataGrid<ProviderHealth>
          label={t('health.providers')}
          items={health.data ?? []}
          rowKey={(entry) => entry.instance}
          columns={[
            { key: 'instance', header: t('health.instance'), render: (entry) => entry.instance },
            {
              key: 'state',
              header: t('health.state'),
              render: (entry) => (
                <Badge color={entry.state === 'closed' ? 'success' : entry.state === 'open' ? 'danger' : 'warning'}>
                  {isKnown(entry.state) ? t(stateLabels[entry.state]) : entry.state}
                </Badge>
              ),
            },
            { key: 'since', header: t('health.since'), render: (entry) => new Date(entry.since).toLocaleString() },
          ]}
        />
      ) : null}
    </section>
  );
}

/** The system status page, for platform administrators: a stub until Phase 9 adds hosts, queues and dependencies. */
export function StatusPage() {
  const { t } = useTranslation('models');
  const styles = useStyles();
  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('health.title')}</Title2>
      <ProviderHealthPanel />
    </main>
  );
}
