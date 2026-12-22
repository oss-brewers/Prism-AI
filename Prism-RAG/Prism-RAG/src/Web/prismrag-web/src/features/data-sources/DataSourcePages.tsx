import {
  Badge,
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Dropdown,
  Field,
  Input,
  Option,
  Switch,
  Text,
  Textarea,
  Title2,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, useNavigate, useParams } from 'react-router';

import { useSessionStore } from '@/api/client';
import {
  dataSourceCommands,
  useConnectors,
  useDataSource,
  useDataSources,
  useLinks,
  useSyncRuns,
  type Connector,
  type DataSource,
  type DataSourceTest,
  type Link,
} from '@/api/dataSources';
import { useDatasets } from '@/api/datasets';
import { messageOf } from '@/api/hooks';
import { SchemaForm, type FormSchema } from '@/components/SchemaForm';
import { currentFormat } from '@/i18n/format';

const useStyles = makeStyles({
  page: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalL, maxWidth: '1100px' },
  panel: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    padding: tokens.spacingHorizontalM,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  list: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    margin: 0,
    padding: 0,
    listStyle: 'none',
  },
  table: {
    borderCollapse: 'collapse',
    width: '100%',
    '& th, & td': { textAlign: 'left', padding: tokens.spacingHorizontalXS },
  },
});

type Method = 'api_key' | 'basic' | 'service_account' | 'oauth' | 'none';

/** The status of a data source as a badge: active, paused, or needing its owner to sign in again. */
function StatusBadge({ status }: { readonly status: string }) {
  const { t } = useTranslation('settings');
  const color = status === 'active' ? 'success' : status === 'paused' ? 'informative' : 'danger';
  return (
    <Badge appearance="tint" color={color}>
      {t(`dataSources.status.${status === 'active' || status === 'paused' ? status : 'needsAuthorization'}`)}
    </Badge>
  );
}

/** The result of a test: valid, or the specific problems found (FR-CON-002). */
function TestResult({ result }: { readonly result: DataSourceTest | undefined }) {
  const { t } = useTranslation('settings');
  if (!result) {
    return null;
  }

  return result.valid ? (
    <Text role="status">{t('dataSources.testPassed')}</Text>
  ) : (
    <div role="alert">
      <Text>{t('dataSources.testFailed')}</Text>
      <ul>
        {result.problems.map((problem) => (
          <li key={problem}>{problem}</li>
        ))}
      </ul>
    </div>
  );
}

/** The credential a data source is created with, by how its connector signs in. */
function CredentialFields({
  method,
  value,
  onChange,
}: {
  readonly method: Method;
  readonly value: Record<string, string>;
  readonly onChange: (value: Record<string, string>) => void;
}) {
  const { t } = useTranslation('settings');
  if (method === 'api_key') {
    return (
      <Field label={t('dataSources.secret')}>
        <Input
          type="password"
          autoComplete="new-password"
          value={value.secret ?? ''}
          onChange={(_, data) => {
            onChange({ secret: data.value });
          }}
        />
      </Field>
    );
  }

  if (method === 'basic') {
    return (
      <div>
        <Field label={t('dataSources.username')}>
          <Input
            value={value.username ?? ''}
            onChange={(_, data) => {
              onChange({ ...value, username: data.value });
            }}
          />
        </Field>
        <Field label={t('dataSources.password')}>
          <Input
            type="password"
            autoComplete="new-password"
            value={value.password ?? ''}
            onChange={(_, data) => {
              onChange({ ...value, password: data.value });
            }}
          />
        </Field>
      </div>
    );
  }

  if (method === 'service_account') {
    return (
      <Field label={t('dataSources.serviceAccount')}>
        <Textarea
          value={value.secret ?? ''}
          onChange={(_, data) => {
            onChange({ secret: data.value });
          }}
        />
      </Field>
    );
  }

  return method === 'oauth' ? <Text>{t('dataSources.oauthAfterCreate')}</Text> : null;
}

/**
 * The data sources of the workspace and the catalogue of connectors (FR-CON-001, FR-CON-002): a new source is
 * configured by the form its connector's schema draws, with the credential its connector signs in with, tested before
 * it is saved, and created.
 */
export function DataSourceCatalogPage() {
  const styles = useStyles();
  const { t } = useTranslation('settings');
  const navigate = useNavigate();
  const connectors = useConnectors();
  const sources = useDataSources();
  const [connector, setConnector] = useState<Connector | undefined>();
  const [name, setName] = useState('');
  const [method, setMethod] = useState<Method>('none');
  const [credential, setCredential] = useState<Record<string, string>>({});
  const [tested, setTested] = useState<DataSourceTest | undefined>();
  const [draft, setDraft] = useState<Record<string, unknown> | undefined>();
  const [error, setError] = useState<string | undefined>();
  const [busy, setBusy] = useState(false);

  const request = (settings: Record<string, unknown>) => ({
    name: name.trim(),
    connectorId: connector?.id ?? '',
    settings,
    ...(method === 'api_key' || method === 'service_account' || method === 'basic'
      ? { credential: { method, ...credential } }
      : {}),
  });

  const choose = (id: string | undefined) => {
    const chosen = connectors.data?.find((item) => item.id === id);
    setConnector(chosen);
    setMethod((chosen?.authMethods[0] as Method | undefined) ?? 'none');
    setCredential({});
    setTested(undefined);
    setDraft(undefined);
  };

  const submit = async (settings: Record<string, unknown>, testOnly: boolean) => {
    setError(undefined);
    setBusy(true);
    try {
      if (testOnly) {
        setDraft(settings);
        setTested(await dataSourceCommands.testDraft(request(settings)));
      } else {
        const created = await dataSourceCommands.create(request(settings));
        if (created) {
          await navigate(`/data-sources/${created.id}`);
        }
      }
    } catch (failure) {
      setError(messageOf(failure));
    } finally {
      setBusy(false);
    }
  };

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('dataSources.title')}</Title2>
      <section className={styles.panel} aria-label={t('dataSources.list')}>
        {sources.data?.length === 0 ? <Text>{t('dataSources.none')}</Text> : null}
        <ul className={styles.list}>
          {sources.data?.map((item) => (
            <li key={item.id} className={styles.row}>
              <RouterLink to={`/data-sources/${item.id}`}>{item.name}</RouterLink>
              <Text>{item.connectorId}</Text>
              <StatusBadge status={item.status} />
            </li>
          ))}
        </ul>
      </section>
      <section className={styles.panel} aria-label={t('dataSources.new')}>
        <Title3 as="h2">{t('dataSources.new')}</Title3>
        <Field label={t('dataSources.connector')}>
          <Dropdown
            value={connector?.displayName ?? ''}
            selectedOptions={connector ? [connector.id] : []}
            onOptionSelect={(_, data) => {
              choose(data.optionValue);
            }}
          >
            {connectors.data?.map((item) => (
              <Option key={item.id} value={item.id}>
                {item.displayName}
              </Option>
            ))}
          </Dropdown>
        </Field>
        {connector ? (
          <>
            <Text>
              {t('dataSources.capabilities', {
                capabilities:
                  connector.capabilities.length > 0 ? connector.capabilities.join(', ') : t('dataSources.fullListing'),
              })}
            </Text>
            <Field label={t('dataSources.name')} required>
              <Input
                value={name}
                onChange={(_, data) => {
                  setName(data.value);
                }}
              />
            </Field>
            <Field label={t('dataSources.signIn')}>
              <Dropdown
                value={t(`dataSources.methods.${method}`)}
                selectedOptions={[method]}
                onOptionSelect={(_, data) => {
                  setMethod((data.optionValue as Method | undefined) ?? 'none');
                  setCredential({});
                }}
              >
                {connector.authMethods.map((item) => (
                  <Option key={item} value={item} text={t(`dataSources.methods.${item as Method}`)}>
                    {t(`dataSources.methods.${item as Method}`)}
                  </Option>
                ))}
              </Dropdown>
            </Field>
            <CredentialFields method={method} value={credential} onChange={setCredential} />
            <SchemaForm
              key={connector.id}
              schema={connector.configSchema as FormSchema}
              submitLabel={t('dataSources.testSettings')}
              busy={busy}
              onSubmit={(settings) => {
                void submit(settings, true);
              }}
            />
            <TestResult result={tested} />
            <Button
              appearance="primary"
              disabled={!draft || name.trim().length === 0 || busy}
              onClick={() => {
                if (draft) {
                  void submit(draft, false);
                }
              }}
            >
              {t('dataSources.create')}
            </Button>
          </>
        ) : null}
        {error ? <Text role="alert">{error}</Text> : null}
      </section>
    </main>
  );
}

function when(value: string | null | undefined) {
  return value ? currentFormat().dateTime(value) : '—';
}

/**
 * A data source (FR-CON-001…003, FR-CON-007): its state and sign-in, tested, paused, resumed, signed in with OAuth in a
 * pop-up, and deleted; its links to datasets with their schedules, a sync, resume, rebuild and prune asked for, and a
 * prune that waits confirmed; and its sync log with the counters and errors of each run.
 */
export function DataSourceDetailPage() {
  const styles = useStyles();
  const { t } = useTranslation('settings');
  const { dataSourceId = '' } = useParams();
  const workspace = useSessionStore((state) => state.workspace);
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const source = useDataSource(dataSourceId);
  const links = useLinks(dataSourceId);
  const runs = useSyncRuns(dataSourceId);
  const datasets = useDatasets();
  const [tested, setTested] = useState<DataSourceTest | undefined>();
  const [error, setError] = useState<string | undefined>();
  const [confirming, setConfirming] = useState<Link | undefined>();
  const [dataset, setDataset] = useState<string | undefined>();
  const [schedule, setSchedule] = useState('30m');
  const [timeZone, setTimeZone] = useState('');
  const [autoParse, setAutoParse] = useState(true);
  const [popup, setPopup] = useState<Window | null>(null);
  const refresh = () => queryClient.invalidateQueries({ queryKey: ['data-sources', workspace ?? 'personal'] });

  // While the sign-in pop-up is open, the source is read again until it closes.
  useEffect(() => {
    if (!popup) {
      return;
    }

    const timer = window.setInterval(() => {
      void refresh();
      if (popup.closed) {
        setPopup(null);
      }
    }, 2000);
    return () => {
      window.clearInterval(timer);
    };
  });

  const run = async (work: () => Promise<unknown>) => {
    setError(undefined);
    try {
      await work();
      await refresh();
    } catch (failure) {
      setError(messageOf(failure));
    }
  };

  const signIn = () =>
    run(async () => {
      const address = await dataSourceCommands.startSignIn(dataSourceId, `/data-sources/${dataSourceId}`);
      if (address) {
        setPopup(window.open(address, 'prismrag-sign-in', 'popup,width=600,height=720'));
      }
    });

  const data: DataSource | undefined = source.data;
  if (!data) {
    return (
      <main className={styles.page}>
        {source.isError ? <Text role="alert">{t('dataSources.notFound')}</Text> : null}
      </main>
    );
  }

  const datasetName = (id: string) => datasets.data?.find((item) => item.id === id)?.name ?? id;

  return (
    <main className={styles.page}>
      <div className={styles.row}>
        <Title2 as="h1">{data.name}</Title2>
        <StatusBadge status={data.status} />
      </div>
      <section className={styles.panel} aria-label={t('dataSources.connection')}>
        <Text>{t('dataSources.connectorIs', { connector: data.connectorId })}</Text>
        <Text>
          {data.hasCredential
            ? t('dataSources.signedIn', {
                method: t(`dataSources.methods.${(data.authMethod ?? 'none') as Method}`),
                account: data.account ?? '—',
              })
            : t('dataSources.notSignedIn')}
        </Text>
        {data.credentialExpiresAt ? (
          <Text>{t('dataSources.expires', { at: when(data.credentialExpiresAt) })}</Text>
        ) : null}
        {data.status === 'needs_authorization' ? <Text role="alert">{t('dataSources.signInAgain')}</Text> : null}
        <div className={styles.row}>
          <Button
            onClick={() => {
              void run(async () => {
                setTested(await dataSourceCommands.test(dataSourceId));
              });
            }}
          >
            {t('dataSources.test')}
          </Button>
          <Button
            onClick={() => {
              void run(() => dataSourceCommands.pause(dataSourceId, data.status !== 'paused'));
            }}
          >
            {data.status === 'paused' ? t('dataSources.resume') : t('dataSources.pause')}
          </Button>
          <Button
            onClick={() => {
              void signIn();
            }}
          >
            {t('dataSources.signInWithOAuth')}
          </Button>
          <Button
            appearance="subtle"
            onClick={() => {
              void run(async () => {
                await dataSourceCommands.remove(dataSourceId);
                await navigate('/data-sources');
              });
            }}
          >
            {t('dataSources.delete')}
          </Button>
        </div>
        <TestResult result={tested} />
      </section>
      <section className={styles.panel} aria-label={t('dataSources.links')}>
        <Title3 as="h2">{t('dataSources.links')}</Title3>
        {links.data?.length === 0 ? <Text>{t('dataSources.noLinks')}</Text> : null}
        <ul className={styles.list}>
          {links.data?.map((item) => (
            <li key={item.id} className={styles.panel} aria-label={datasetName(item.dataset)}>
              <div className={styles.row}>
                <RouterLink to={`/datasets/${item.dataset}`}>{datasetName(item.dataset)}</RouterLink>
                <Text>{t('dataSources.schedule', { schedule: item.schedule, timeZone: item.timeZone ?? 'UTC' })}</Text>
                <Text>{t('dataSources.items', { count: item.items })}</Text>
                <Text>{t('dataSources.nextSync', { at: when(item.nextSyncAt) })}</Text>
                {item.status === 'awaiting_confirmation' ? (
                  <Badge color="warning" appearance="tint">
                    {t('dataSources.awaitingConfirmation')}
                  </Badge>
                ) : null}
              </div>
              <div className={styles.row}>
                {(['sync', 'resume', 'rebuild', 'prune'] as const).map((action) => (
                  <Button
                    key={action}
                    size="small"
                    onClick={() => {
                      void run(() => dataSourceCommands.act(dataSourceId, item.id, action));
                    }}
                  >
                    {t(`dataSources.actions.${action}`)}
                  </Button>
                ))}
                {item.status === 'awaiting_confirmation' ? (
                  <Button
                    size="small"
                    appearance="primary"
                    onClick={() => {
                      setConfirming(item);
                    }}
                  >
                    {t('dataSources.actions.confirmPrune')}
                  </Button>
                ) : null}
                <Button
                  size="small"
                  appearance="subtle"
                  onClick={() => {
                    void run(() => dataSourceCommands.removeLink(dataSourceId, item.id));
                  }}
                >
                  {t('dataSources.unlink')}
                </Button>
              </div>
            </li>
          ))}
        </ul>
        <div className={styles.row} aria-label={t('dataSources.newLink')} role="group">
          <Field label={t('dataSources.dataset')}>
            <Dropdown
              value={dataset ? datasetName(dataset) : ''}
              selectedOptions={dataset ? [dataset] : []}
              onOptionSelect={(_, chosen) => {
                setDataset(chosen.optionValue);
              }}
            >
              {datasets.data?.map((item) => (
                <Option key={item.id} value={item.id}>
                  {item.name}
                </Option>
              ))}
            </Dropdown>
          </Field>
          <Field label={t('dataSources.scheduleField')} hint={t('dataSources.scheduleHint')}>
            <Input
              value={schedule}
              onChange={(_, changed) => {
                setSchedule(changed.value);
              }}
            />
          </Field>
          <Field label={t('dataSources.timeZone')}>
            <Input
              value={timeZone}
              placeholder={t('dataSources.timeZonePlaceholder')}
              onChange={(_, changed) => {
                setTimeZone(changed.value);
              }}
            />
          </Field>
          <Switch
            label={t('dataSources.autoParse')}
            checked={autoParse}
            onChange={(_, changed) => {
              setAutoParse(changed.checked);
            }}
          />
          <Button
            appearance="primary"
            disabled={!dataset}
            onClick={() => {
              void run(() =>
                dataSourceCommands.createLink(dataSourceId, {
                  dataset: dataset ?? '',
                  schedule,
                  autoParse,
                  ...(timeZone ? { timeZone } : {}),
                }),
              );
            }}
          >
            {t('dataSources.link')}
          </Button>
        </div>
      </section>
      <section className={styles.panel} aria-label={t('dataSources.log')}>
        <Title3 as="h2">{t('dataSources.log')}</Title3>
        <table className={styles.table} aria-label={t('dataSources.log')}>
          <thead>
            <tr>
              <th>{t('dataSources.columns.kind')}</th>
              <th>{t('dataSources.columns.status')}</th>
              <th>{t('dataSources.columns.started')}</th>
              <th>{t('dataSources.columns.finished')}</th>
              <th>{t('dataSources.columns.counts')}</th>
              <th>{t('dataSources.columns.error')}</th>
            </tr>
          </thead>
          <tbody>
            {runs.data?.map((item) => (
              <tr key={item.id}>
                <td>{t(`dataSources.kinds.${item.kind as 'sync' | 'prune' | 'rebuild'}`)}</td>
                <td>{item.status}</td>
                <td>{when(item.startedAt)}</td>
                <td>{when(item.finishedAt)}</td>
                <td>{t('dataSources.counts', { ...item.counters })}</td>
                <td>{item.error ?? ''}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </section>
      {error ? <Text role="alert">{error}</Text> : null}
      <Dialog
        open={confirming !== undefined}
        onOpenChange={(_, state) => {
          if (!state.open) {
            setConfirming(undefined);
          }
        }}
      >
        <DialogSurface>
          <DialogBody>
            <DialogTitle>{t('dataSources.confirmTitle')}</DialogTitle>
            <DialogContent>
              {t('dataSources.confirmText', { dataset: confirming ? datasetName(confirming.dataset) : '' })}
            </DialogContent>
            <DialogActions>
              <Button
                appearance="primary"
                onClick={() => {
                  const target = confirming;
                  setConfirming(undefined);
                  if (target) {
                    void run(() => dataSourceCommands.act(dataSourceId, target.id, 'confirm-prune'));
                  }
                }}
              >
                {t('dataSources.actions.confirmPrune')}
              </Button>
              <Button
                onClick={() => {
                  setConfirming(undefined);
                }}
              >
                {t('dataSources.cancel')}
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
    </main>
  );
}
