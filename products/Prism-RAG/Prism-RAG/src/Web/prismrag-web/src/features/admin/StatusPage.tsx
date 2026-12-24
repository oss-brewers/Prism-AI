import { Badge, Button, Spinner, Text, Title3, makeStyles, tokens } from '@fluentui/react-components';
import { useTranslation } from 'react-i18next';

import {
  useSystemStatus,
  type ActiveWork,
  type DependencyStatus,
  type HostStatus,
  type QueueStatus,
} from '@/api/admin';
import { useProviderHealth, type ProviderHealth } from '@/api/models';
import { DataGrid, EmptyState, ErrorState } from '@/components';
import { currentFormat } from '@/i18n/format';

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
      {health.error ? <ErrorState title={t('health.error')} error={health.error} /> : null}
      {health.data?.length === 0 ? <EmptyState title={t('health.none')} /> : null}
      {(health.data ?? []).length > 0 ? (
        <DataGrid<ProviderHealth>
          label={t('health.providers')}
          items={health.data ?? []}
          rowKey={(entry) => entry.instance}
          columns={[
            { key: 'instance', header: t('health.instance'), render: (entry) => <Raw>{entry.instance}</Raw> },
            {
              key: 'state',
              header: t('health.state'),
              render: (entry) => (
                <Badge color={entry.state === 'closed' ? 'success' : entry.state === 'open' ? 'danger' : 'warning'}>
                  {isKnown(entry.state) ? t(stateLabels[entry.state]) : entry.state}
                </Badge>
              ),
            },
            {
              key: 'since',
              header: t('health.since'),
              render: (entry) => <Raw>{currentFormat().dateTime(entry.since)}</Raw>,
            },
          ]}
        />
      ) : null}
    </section>
  );
}

/**
 * A value the system names (a port, plugin, host, role, queue or kind of work), a date already formatted for the reader's
 * locale, or the server's own diagnostic text: shown as it is, and marked so that it is not translated.
 */
function Raw({ children }: { readonly children: string }) {
  return <span translate="no">{children}</span>;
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
      {status.isLoading ? <Spinner label={t('loading')} /> : null}
      {status.error ? <ErrorState title={t('status.error')} error={status.error} /> : null}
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
                { key: 'name', header: t('status.dependency'), render: (dependency) => <Raw>{dependency.name}</Raw> },
                {
                  key: 'provider',
                  header: t('status.provider'),
                  render: (dependency) => <Raw>{dependency.provider ?? ''}</Raw>,
                },
                {
                  key: 'state',
                  header: t('status.health'),
                  render: (dependency) => <StateBadge state={dependency.state} />,
                },
                {
                  key: 'detail',
                  header: t('status.detail'),
                  render: (dependency) => <Raw>{dependency.description ?? ''}</Raw>,
                },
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
                  { key: 'host', header: t('status.host'), render: (host) => <Raw>{host.hostId}</Raw> },
                  { key: 'kind', header: t('status.kind'), render: (host) => <Raw>{host.kind}</Raw> },
                  { key: 'roles', header: t('status.roles'), render: (host) => <Raw>{host.roles.join(', ')}</Raw> },
                  { key: 'version', header: t('status.version'), render: (host) => <Raw>{host.version}</Raw> },
                  { key: 'state', header: t('status.health'), render: (host) => <StateBadge state={host.state} /> },
                  {
                    key: 'seen',
                    header: t('status.lastSeen'),
                    render: (host) => <Raw>{currentFormat().dateTime(host.lastSeenAt)}</Raw>,
                  },
                  {
                    key: 'queues',
                    header: t('status.servedQueues'),
                    render: (host) => (
                      <Raw>
                        {Object.entries(host.queues)
                          .map(([queue, concurrency]) => `${queue} × ${String(concurrency)}`)
                          .join(', ')}
                      </Raw>
                    ),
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
                  { key: 'queue', header: t('status.queue'), render: (queue) => <Raw>{queue.queue}</Raw> },
                  { key: 'ready', header: t('status.ready'), render: (queue) => String(queue.ready) },
                  { key: 'leased', header: t('status.leased'), render: (queue) => String(queue.leased) },
                  { key: 'delayed', header: t('status.delayed'), render: (queue) => String(queue.delayed) },
                  { key: 'dead', header: t('status.dead'), render: (queue) => String(queue.deadLettered) },
                  {
                    key: 'age',
                    header: t('status.age'),
                    render: (queue) =>
                      queue.error !== null ? (
                        <Raw>{queue.error}</Raw>
                      ) : queue.oldestReadySeconds === null ? (
                        ''
                      ) : (
                        t('status.seconds', { value: queue.oldestReadySeconds })
                      ),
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
                {
                  key: 'kind',
                  header: t('status.work'),
                  render: (work) => <Raw>{`${work.kind} (${work.state})`}</Raw>,
                },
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
