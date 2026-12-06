import {
  Badge,
  Button,
  Field,
  Input,
  Link,
  Spinner,
  Text,
  Title2,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import {
  useExports,
  useQuotas,
  useRetention,
  useSetRetention,
  useStartExport,
  useUsage,
  usageExportPath,
  type Quota,
  type RetentionSetting,
  type UsageLine,
  type WorkspaceExport,
} from '@/api/dataLifecycle';
import { messageOf } from '@/api/hooks';
import { DataGrid, EmptyState, ErrorState, validation } from '@/components';

import { useCurrentWorkspace } from './WorkspaceSwitcher';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  section: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  period: { display: 'flex', columnGap: tokens.spacingHorizontalM, alignItems: 'flex-end', flexWrap: 'wrap' },
  totals: {
    display: 'flex',
    columnGap: tokens.spacingHorizontalXXL,
    rowGap: tokens.spacingVerticalS,
    flexWrap: 'wrap',
  },
  total: { display: 'flex', flexDirection: 'column' },
  value: { display: 'flex', columnGap: tokens.spacingHorizontalS, alignItems: 'flex-end' },
});

function day(date: Date): string {
  return date.toISOString().slice(0, 10);
}

/** A whole number with the separators of the reader's language. */
function count(value: number | string | null | undefined): string {
  return value === null || value === undefined ? '—' : Number(value).toLocaleString();
}

/** Bytes in the largest unit that keeps the number readable. */
function bytes(value: number | string | null | undefined): string {
  if (value === null || value === undefined) {
    return '—';
  }

  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let amount = Number(value);
  let unit = 0;
  while (amount >= 1024 && unit < units.length - 1) {
    amount /= 1024;
    unit++;
  }

  return `${amount.toLocaleString(undefined, { maximumFractionDigits: unit === 0 ? 0 : 1 })} ${units[unit]}`;
}

function quotaValue(quota: Quota, value: number | string | null | undefined): string {
  return quota.kind === 'storage' ? bytes(value) : count(value);
}

const quotaStates = { ok: 'success', warning: 'warning', exceeded: 'danger' } as const;

const quotaKindKeys = {
  storage: 'quotas.kinds.storage',
  documents: 'quotas.kinds.documents',
  pagesPerMonth: 'quotas.kinds.pagesPerMonth',
  tokensPerMonth: 'quotas.kinds.tokensPerMonth',
  concurrentRuns: 'quotas.kinds.concurrentRuns',
} as const;

const quotaStateKeys = {
  ok: 'quotas.states.ok',
  warning: 'quotas.states.warning',
  exceeded: 'quotas.states.exceeded',
} as const;

const categoryKeys = {
  conversations: 'retention.categories.conversations',
  runHistory: 'retention.categories.runHistory',
  logs: 'retention.categories.logs',
  audit: 'retention.categories.audit',
  temporaryBlobs: 'retention.categories.temporaryBlobs',
  softDeleted: 'retention.categories.softDeleted',
} as const;

const unitKeys = {
  days: 'retention.units.days',
  hours: 'retention.units.hours',
  months: 'retention.units.months',
} as const;

const exportStateKeys = {
  running: 'export.states.running',
  succeeded: 'export.states.succeeded',
  failed: 'export.states.failed',
  expired: 'export.states.expired',
} as const;

/** What the reader is shown for a value the server names: its string, or the value itself when this client does not know it. */
function named<TKey extends string>(
  t: (key: TKey) => string,
  keys: Readonly<Record<string, TKey>>,
  value: string,
): string {
  const key = keyOf(keys, value);
  return key ? t(key) : value;
}

/** The key of a value the server names, or undefined for one this client does not know. */
function keyOf<TKey extends string>(keys: Readonly<Record<string, TKey>>, value: string): TKey | undefined {
  return Object.hasOwn(keys, value) ? keys[value] : undefined;
}

/** The workspace's quotas (FR-ADM-007): use, soft and hard limits, and where each stands. */
function QuotasSection({ workspace }: { readonly workspace: string | undefined }) {
  const { t } = useTranslation('settings');
  const styles = useStyles();
  const quotas = useQuotas(workspace);
  return (
    <section className={styles.section} aria-labelledby="quotas-title">
      <Title3 as="h2" id="quotas-title">
        {t('quotas.title')}
      </Title3>
      <Text>{t('quotas.intro')}</Text>
      {quotas.error ? <ErrorState title={t('quotas.error')} message={messageOf(quotas.error)} /> : null}
      {quotas.data ? (
        <DataGrid<Quota>
          label={t('quotas.title')}
          items={quotas.data.quotas}
          rowKey={(quota) => quota.kind}
          columns={[
            { key: 'kind', header: t('quotas.kind'), render: (quota) => named(t, quotaKindKeys, quota.kind) },
            { key: 'used', header: t('quotas.used'), render: (quota) => quotaValue(quota, quota.used) },
            { key: 'soft', header: t('quotas.soft'), render: (quota) => quotaValue(quota, quota.softLimit) },
            { key: 'hard', header: t('quotas.hard'), render: (quota) => quotaValue(quota, quota.hardLimit) },
            {
              key: 'state',
              header: t('quotas.state'),
              render: (quota) => (
                <Badge color={keyOf(quotaStates, quota.state) ?? 'informative'}>
                  {named(t, quotaStateKeys, quota.state)}
                </Badge>
              ),
            },
          ]}
        />
      ) : null}
    </section>
  );
}

/**
 * The workspace's usage (FR-ADM-006), for its owners and admins: the totals of a period, its lines by day, feature,
 * model and user, the export as CSV, and the quotas.
 */
export function UsagePage() {
  const { t } = useTranslation('settings');
  const styles = useStyles();
  const { current } = useCurrentWorkspace();
  const today = new Date();
  const [from, setFrom] = useState(day(new Date(today.getTime() - 29 * 24 * 3600 * 1000)));
  const [to, setTo] = useState(day(today));
  const usage = useUsage(current?.id, from, to);
  const totals = usage.data?.totals;
  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('usage.title')}</Title2>
      <div className={styles.period}>
        <Field label={t('usage.from')}>
          <Input
            type="date"
            value={from}
            onChange={(_, data) => {
              setFrom(data.value);
            }}
          />
        </Field>
        <Field label={t('usage.to')}>
          <Input
            type="date"
            value={to}
            onChange={(_, data) => {
              setTo(data.value);
            }}
          />
        </Field>
        {current ? (
          <Link href={usageExportPath(current.id, from, to)} download>
            {t('usage.export')}
          </Link>
        ) : null}
      </div>
      {usage.error ? <ErrorState title={t('usage.error')} message={messageOf(usage.error)} /> : null}
      {usage.isLoading ? <Spinner label={t('usage.loading')} /> : null}
      {totals ? (
        <section className={styles.totals} aria-label={t('usage.totals')}>
          {(
            [
              ['usage.calls', count(totals.calls)],
              ['usage.inputTokens', count(totals.inputTokens)],
              ['usage.outputTokens', count(totals.outputTokens)],
              ['usage.documents', count(totals.documents)],
              ['usage.pages', count(totals.pages)],
              ['usage.storage', bytes(totals.storageBytes)],
            ] as const
          ).map(([name, value]) => (
            <div key={name} className={styles.total}>
              <Text size={200}>{t(name)}</Text>
              <Text size={500} weight="semibold">
                {value}
              </Text>
            </div>
          ))}
        </section>
      ) : null}
      {usage.data?.lines.length === 0 ? <EmptyState title={t('usage.none')} /> : null}
      {usage.data && usage.data.lines.length > 0 ? (
        <DataGrid<UsageLine>
          label={t('usage.lines')}
          items={usage.data.lines}
          rowKey={(line) =>
            `${line.day}|${line.feature}|${line.provider}|${line.instance}|${line.model}|${line.userId ?? ''}`
          }
          columns={[
            { key: 'day', header: t('usage.day'), render: (line) => line.day },
            { key: 'feature', header: t('usage.feature'), render: (line) => line.feature || '—' },
            { key: 'model', header: t('usage.model'), render: (line) => line.model || '—' },
            { key: 'calls', header: t('usage.calls'), render: (line) => count(line.calls) },
            {
              key: 'tokens',
              header: t('usage.tokens'),
              render: (line) => count(Number(line.inputTokens) + Number(line.outputTokens)),
            },
            { key: 'documents', header: t('usage.documents'), render: (line) => count(line.documents) },
            { key: 'pages', header: t('usage.pages'), render: (line) => count(line.pages) },
            { key: 'storage', header: t('usage.storage'), render: (line) => bytes(line.storageBytes) },
          ]}
        />
      ) : null}
      <QuotasSection workspace={current?.id} />
    </main>
  );
}

/** One retention period: the value in effect, a field to set the workspace's own, and a way back to the platform's. */
function RetentionRow({
  setting,
  workspace,
}: {
  readonly setting: RetentionSetting;
  readonly workspace: string | undefined;
}) {
  const { t } = useTranslation('settings');
  const styles = useStyles();
  const set = useSetRetention(workspace);
  const [value, setValue] = useState(String(setting.value));
  const categoryKey = keyOf(categoryKeys, setting.category);
  const unitKey = keyOf(unitKeys, setting.unit);
  const label = categoryKey ? t(categoryKey) : setting.category;
  return (
    <div className={styles.value}>
      <Field
        label={`${label} (${unitKey ? t(unitKey) : setting.unit})`}
        hint={setting.overridden ? t('retention.own', { value: setting.platformValue }) : t('retention.platform')}
        {...validation(set.error ? messageOf(set.error) : undefined)}
      >
        <Input
          type="number"
          min={0}
          value={value}
          disabled={!setting.workspaceMayOverride}
          onChange={(_, data) => {
            setValue(data.value);
          }}
        />
      </Field>
      {setting.workspaceMayOverride ? (
        <>
          <Button
            disabled={set.isPending || value.trim() === ''}
            onClick={() => {
              set.mutate({ category: setting.category, value: Number(value) });
            }}
            aria-label={t('retention.saveOne', { category: label })}
          >
            {t('retention.save')}
          </Button>
          {setting.overridden ? (
            <Button
              appearance="subtle"
              disabled={set.isPending}
              onClick={() => {
                set.mutate(
                  { category: setting.category, value: null },
                  {
                    onSuccess: () => {
                      setValue(String(setting.platformValue));
                    },
                  },
                );
              }}
              aria-label={t('retention.resetOne', { category: label })}
            >
              {t('retention.reset')}
            </Button>
          ) : null}
        </>
      ) : (
        <Text size={200}>{t('retention.platformOnly')}</Text>
      )}
    </div>
  );
}

const exportStates = { running: 'informative', succeeded: 'success', failed: 'danger', expired: 'subtle' } as const;

/**
 * The workspace's data (FR-ADM-012, NFR-PRIV-004), for its owners and admins: how long each kind of record is kept,
 * and exports of its configuration and content as an archive whose download works for a limited time.
 */
export function DataRetentionPage() {
  const { t } = useTranslation('settings');
  const styles = useStyles();
  const { current } = useCurrentWorkspace();
  const retention = useRetention(current?.id);
  const exports = useExports(current?.id);
  const start = useStartExport(current?.id);
  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('retention.title')}</Title2>
      <section className={styles.section} aria-labelledby="retention-title">
        <Title3 as="h2" id="retention-title">
          {t('retention.periods')}
        </Title3>
        <Text>{t('retention.intro')}</Text>
        {retention.error ? <ErrorState title={t('retention.error')} message={messageOf(retention.error)} /> : null}
        {(retention.data ?? []).map((setting) => (
          <RetentionRow
            key={`${setting.category}:${setting.value}:${setting.overridden}`}
            setting={setting}
            workspace={current?.id}
          />
        ))}
      </section>
      <section className={styles.section} aria-labelledby="export-title">
        <Title3 as="h2" id="export-title">
          {t('export.title')}
        </Title3>
        <Text>{t('export.intro')}</Text>
        <div className={styles.period}>
          <Button
            appearance="primary"
            disabled={start.isPending || !current}
            onClick={() => {
              start.mutate(undefined);
            }}
          >
            {t('export.start')}
          </Button>
          <Button
            onClick={() => {
              void exports.refetch();
            }}
          >
            {t('export.refresh')}
          </Button>
        </div>
        {start.error ? <ErrorState title={t('export.startError')} message={messageOf(start.error)} /> : null}
        {exports.error ? <ErrorState title={t('export.error')} message={messageOf(exports.error)} /> : null}
        {exports.data?.length === 0 ? <EmptyState title={t('export.none')} /> : null}
        {exports.data && exports.data.length > 0 ? (
          <DataGrid<WorkspaceExport>
            label={t('export.title')}
            items={exports.data}
            rowKey={(entry) => entry.operationId}
            columns={[
              {
                key: 'created',
                header: t('export.created'),
                render: (entry) => new Date(entry.createdAt).toLocaleString(),
              },
              {
                key: 'status',
                header: t('export.status'),
                render: (entry) => (
                  <Badge color={keyOf(exportStates, entry.status) ?? 'informative'}>
                    {named(t, exportStateKeys, entry.status)}
                  </Badge>
                ),
              },
              { key: 'size', header: t('export.size'), render: (entry) => bytes(entry.sizeBytes) },
              {
                key: 'download',
                header: t('export.download'),
                render: (entry) =>
                  entry.downloadPath ? (
                    <Link href={entry.downloadPath} download>
                      {t('export.downloadUntil', {
                        until: entry.expiresAt ? new Date(entry.expiresAt).toLocaleString() : '',
                      })}
                    </Link>
                  ) : (
                    '—'
                  ),
              },
            ]}
          />
        ) : null}
      </section>
    </main>
  );
}
