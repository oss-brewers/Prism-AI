import { Badge, Button, Text, Title3, makeStyles, tokens } from '@fluentui/react-components';
import { useTranslation } from 'react-i18next';

import {
  useSystemStatus,
  type ActiveWork,
  type DependencyStatus,
  type HostStatus,
  type QueueStatus,
} from '@/api/admin';
import { messageOf } from '@/api/hooks';
import { useProviderHealth, type ProviderHealth } from '@/api/models';
import { DataGrid, EmptyState, ErrorState } from '@/components';

import { AdminPage } from './AdminLayout';

const useStyles = makeStyles({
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

function stateColor(state: string) {
  return state === 'healthy' || state === 'running'
    ? 'success'
    : state === 'degraded' || state === 'unknown'
      ? 'warning'
      : 'danger';
}

/** A state as a badge, in the administrator's words. */
function StateBadge({ state }: { readonly state: string }) {
  const { t } = useTranslation('admin');
  return <Badge color={stateColor(state)}>{t(`status.states.${state as 'healthy'}`, { defaultValue: state })}</Badge>;
}

/**
 * The system status page (FR-ADM-002), for platform administrators: the health of each dependency, the hosts with their
 * roles, version and last heartbeat (a host silent for 30 seconds is missing), the depth and age of each queue, the work
 * in flight, and the model providers' circuits.
 */
export function StatusPage() {
  const { t } = useTranslation('admin');
  const styles = useStyles();
  const status = useSystemStatus();
  const data = status.data;
  return (
    <AdminPage title={t('status.title')}>
      <div>
        <Button
          onClick={() => {
            void status.refetch();
          }}
          disabled={status.isFetching}
        >
          {t('status.refresh')}
        </Button>
      </div>
      {status.error ? <ErrorState title={t('status.error')} message={messageOf(status.error)} /> : null}
      {data ? (
        <>
          <Text weight="semibold">{t('status.state', { state: t(`status.states.${data.state as 'healthy'}`) })}</Text>
          <section className={styles.section} aria-labelledby="status-dependencies">
            <Title3 as="h2" id="status-dependencies">
              {t('status.dependencies')}
            </Title3>
            <DataGrid<DependencyStatus>
              label={t('status.dependencies')}
              items={data.dependencies}
              rowKey={(dependency) => dependency.name}
              columns={[
                { key: 'name', header: t('status.dependency'), render: (dependency) => dependency.name },
                { key: 'provider', header: t('status.provider'), render: (dependency) => dependency.provider ?? '' },
                {
                  key: 'state',
                  header: t('status.health'),
                  render: (dependency) => <StateBadge state={dependency.state} />,
                },
                { key: 'detail', header: t('status.detail'), render: (dependency) => dependency.description ?? '' },
                {
                  key: 'duration',
                  header: t('status.duration'),
                  render: (dependency) => t('status.milliseconds', { value: dependency.durationMilliseconds }),
                },
              ]}
            />
          </section>
          <section className={styles.section} aria-labelledby="status-hosts">
            <Title3 as="h2" id="status-hosts">
              {t('status.hosts')}
            </Title3>
            {data.hosts.length === 0 ? <EmptyState title={t('status.noHosts')} /> : null}
            {data.hosts.length > 0 ? (
              <DataGrid<HostStatus>
                label={t('status.hosts')}
                items={data.hosts}
                rowKey={(host) => host.hostId}
                columns={[
                  { key: 'host', header: t('status.host'), render: (host) => host.hostId },
                  { key: 'kind', header: t('status.kind'), render: (host) => host.kind },
                  { key: 'roles', header: t('status.roles'), render: (host) => host.roles.join(', ') },
                  { key: 'version', header: t('status.version'), render: (host) => host.version },
                  { key: 'state', header: t('status.health'), render: (host) => <StateBadge state={host.state} /> },
                  {
                    key: 'seen',
                    header: t('status.lastSeen'),
                    render: (host) => new Date(host.lastSeenAt).toLocaleString(),
                  },
                  {
                    key: 'queues',
                    header: t('status.servedQueues'),
                    render: (host) =>
                      Object.entries(host.queues)
                        .map(([queue, concurrency]) => `${queue} × ${String(concurrency)}`)
                        .join(', '),
                  },
                ]}
              />
            ) : null}
          </section>
          <section className={styles.section} aria-labelledby="status-queues">
            <Title3 as="h2" id="status-queues">
              {t('status.queues')}
            </Title3>
            {data.queues.length === 0 ? <EmptyState title={t('status.noQueues')} /> : null}
            {data.queues.length > 0 ? (
              <DataGrid<QueueStatus>
                label={t('status.queues')}
                items={data.queues}
                rowKey={(queue) => queue.queue}
                columns={[
                  { key: 'queue', header: t('status.queue'), render: (queue) => queue.queue },
                  { key: 'ready', header: t('status.ready'), render: (queue) => String(queue.ready) },
                  { key: 'leased', header: t('status.leased'), render: (queue) => String(queue.leased) },
                  { key: 'delayed', header: t('status.delayed'), render: (queue) => String(queue.delayed) },
                  { key: 'dead', header: t('status.dead'), render: (queue) => String(queue.deadLettered) },
                  {
                    key: 'age',
                    header: t('status.age'),
                    render: (queue) =>
                      queue.error ??
                      (queue.oldestReadySeconds === null
                        ? ''
                        : t('status.seconds', { value: queue.oldestReadySeconds })),
                  },
                ]}
              />
            ) : null}
          </section>
          <section className={styles.section} aria-labelledby="status-active">
            <Title3 as="h2" id="status-active">
              {t('status.active')}
            </Title3>
            <DataGrid<ActiveWork>
              label={t('status.active')}
              items={data.active}
              rowKey={(work) => `${work.kind}/${work.state}`}
              columns={[
                { key: 'kind', header: t('status.work'), render: (work) => `${work.kind} (${work.state})` },
                { key: 'count', header: t('status.count'), render: (work) => String(work.count) },
              ]}
            />
          </section>
        </>
      ) : null}
      <ProviderHealthPanel />
    </AdminPage>
  );
}
