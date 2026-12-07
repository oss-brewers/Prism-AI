import {
  Badge,
  Button,
  Card,
  CardHeader,
  Dialog,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  MessageBar,
  MessageBarBody,
  Spinner,
  Switch,
  Text,
  Title2,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { fieldErrors, messageOf } from '@/api/hooks';
import {
  useAddManualModel,
  useCheckInstance,
  useCreateInstance,
  useDeleteInstance,
  useInstanceBalance,
  useInstanceModels,
  useModelProviders,
  useProviderInstances,
  useRemoveManualModel,
  useSetModelEnabled,
  useUpdateInstance,
  type ConnectionCheck,
  type InstanceModel,
  type ModelProvider,
  type ProviderInstance,
} from '@/api/models';
import { ConfirmDialog, DataGrid, EmptyState, ErrorState } from '@/components';
import { SchemaForm, type FormSchema } from '@/components/SchemaForm';

import { DefaultModelsPanel } from './DefaultModelsPanel';
import { ModelPlaygroundDialog, playgroundKinds } from './ModelPlaygroundDialog';
import { useCurrentWorkspace } from './WorkspaceSwitcher';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXL,
    padding: tokens.spacingHorizontalXXL,
  },
  cards: { display: 'flex', flexWrap: 'wrap', gap: tokens.spacingHorizontalM },
  card: { width: '280px' },
  badges: { display: 'flex', flexWrap: 'wrap', gap: tokens.spacingHorizontalXS },
  section: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  actions: { display: 'flex', flexWrap: 'wrap', gap: tokens.spacingHorizontalS },
});

/** The fields of an instance's form: its own, then the settings its provider's schema describes. */
const ownFields = ['name', 'baseUrl', 'region', 'apiKey'] as const;

/** The capabilities of a provider or model, each in the user's language; one the client does not know, as it is. */
function Badges({ items }: { readonly items: readonly string[] }) {
  const styles = useStyles();
  const { t } = useTranslation('models');
  return (
    <span className={styles.badges}>
      {items.map((item) => (
        <Badge key={item} appearance="tint">
          {t(`models.${item}`, { defaultValue: item })}
        </Badge>
      ))}
    </span>
  );
}

/**
 * The workspace's model providers (FR-MOD-003…009): the catalogue to connect from, the connected instances with their
 * connection checks and models, and the default model of each capability. Owners and admins manage them.
 */
export function ModelProvidersPage() {
  const { t } = useTranslation('models');
  const styles = useStyles();
  const { current } = useCurrentWorkspace();
  if (!current) {
    return <Spinner label={t('loading')} />;
  }

  const canManage = current.role === 'owner' || current.role === 'admin';
  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('title')}</Title2>
      <Text>{t('intro')}</Text>
      {canManage ? (
        <>
          <Catalogue />
          <Instances />
        </>
      ) : (
        <EmptyState title={t('readOnly')} />
      )}
      <DefaultModelsPanel canManage={canManage} />
    </main>
  );
}

function Catalogue() {
  const { t } = useTranslation('models');
  const styles = useStyles();
  const providers = useModelProviders();
  const [adding, setAdding] = useState<ModelProvider | undefined>();
  return (
    <section className={styles.section} aria-labelledby="catalogue">
      <Title3 as="h2" id="catalogue">
        {t('catalogue.title')}
      </Title3>
      {providers.error ? <ErrorState title={t('catalogue.error')} error={providers.error} /> : null}
      <div className={styles.cards}>
        {(providers.data ?? []).map((provider) => (
          <Card key={provider.id} className={styles.card}>
            <CardHeader header={<Text weight="semibold">{provider.displayName}</Text>} />
            <Badges items={provider.capabilities} />
            <Button
              onClick={() => {
                setAdding(provider);
              }}
            >
              {t('catalogue.add', { name: provider.displayName })}
            </Button>
          </Card>
        ))}
      </div>
      {adding ? (
        <InstanceDialog
          provider={adding}
          onClose={() => {
            setAdding(undefined);
          }}
        />
      ) : null}
    </section>
  );
}

/** The form of an instance: its name, address, region and key, and its provider's own settings. */
interface InstanceLabels {
  readonly name: string;
  readonly baseUrl: string;
  readonly region: string;
  readonly apiKey: string;
}

function instanceSchema(provider: ModelProvider, labels: InstanceLabels): FormSchema {
  const settings = (provider.settingsSchema ?? {}) as FormSchema;
  return {
    type: 'object',
    properties: {
      name: { type: 'string', title: labels.name },
      baseUrl: { type: 'string', title: labels.baseUrl },
      ...(provider.regions.length > 0
        ? { region: { type: 'string', title: labels.region, enum: provider.regions } }
        : {}),
      apiKey: { type: 'string', title: labels.apiKey, format: 'secret' },
      ...(settings.properties ?? {}),
    },
    required: ['name', ...(settings.required ?? [])],
  };
}

/** The settings of a submitted form, as the text values the API keeps. */
function settingsOf(model: Record<string, unknown>): Record<string, string> {
  return Object.fromEntries(
    Object.entries(model)
      .filter(
        ([name, value]) => !(ownFields as readonly string[]).includes(name) && value !== undefined && value !== null,
      )
      .map(([name, value]) => [
        name,
        typeof value === 'string' || typeof value === 'number' || typeof value === 'boolean'
          ? String(value)
          : JSON.stringify(value),
      ]),
  );
}

function text(value: unknown): string | null {
  return typeof value === 'string' && value.length > 0 ? value : null;
}

function InstanceDialog({
  provider,
  instance,
  onClose,
}: {
  readonly provider: ModelProvider;
  readonly instance?: ProviderInstance;
  readonly onClose: () => void;
}) {
  const { t } = useTranslation('models');
  const create = useCreateInstance();
  const update = useUpdateInstance();
  const failure = instance ? update.error : create.error;
  // The API names a provider setting `settings.<name>`; the form has the settings beside the instance's own fields.
  const errors = Object.fromEntries(
    Object.entries(fieldErrors(failure)).map(([field, message]) => [field.replace(/^settings\./, ''), message]),
  );
  const initial = instance
    ? {
        name: instance.name,
        baseUrl: instance.baseUrl ?? undefined,
        region: instance.region ?? undefined,
        ...instance.settings,
      }
    : {};

  const submit = (model: Record<string, unknown>) => {
    const fields = {
      name: String(model.name),
      baseUrl: text(model.baseUrl),
      region: text(model.region),
      settings: settingsOf(model),
    };
    const apiKey = text(model.apiKey);
    if (instance) {
      update.mutate({ id: instance.id, change: { ...fields, ...(apiKey ? { apiKey } : {}) } }, { onSuccess: onClose });
    } else {
      create.mutate({ providerId: provider.id, ...fields, apiKey }, { onSuccess: onClose });
    }
  };

  return (
    <Dialog
      open
      onOpenChange={(_, data) => {
        if (!data.open) onClose();
      }}
    >
      <DialogSurface>
        <DialogBody>
          <DialogTitle>
            {instance
              ? t('instance.editTitle', { name: instance.name })
              : t('instance.addTitle', { provider: provider.displayName })}
          </DialogTitle>
          <DialogContent>
            {failure && Object.keys(errors).length === 0 ? (
              <ErrorState title={t('catalogue.error')} error={failure} />
            ) : null}
            <SchemaForm
              schema={instanceSchema(provider, {
                name: t('instance.name'),
                baseUrl: t('instance.baseUrl'),
                region: t('instance.region'),
                apiKey: instance ? t('instance.apiKeyKeep') : t('instance.apiKey'),
              })}
              initial={initial}
              submitLabel={instance ? t('instance.save') : t('instance.add')}
              busy={create.isPending || update.isPending}
              errors={errors}
              onSubmit={submit}
            />
          </DialogContent>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

function Instances() {
  const { t } = useTranslation('models');
  const styles = useStyles();
  const instances = useProviderInstances();
  const providers = useModelProviders();
  if (instances.error) {
    return <ErrorState title={t('instances.error')} error={instances.error} />;
  }

  return (
    <section className={styles.section} aria-labelledby="instances">
      <Title3 as="h2" id="instances">
        {t('instances.title')}
      </Title3>
      {instances.data?.length === 0 ? <EmptyState title={t('instances.none')} /> : null}
      {(instances.data ?? []).map((instance) => (
        <InstanceCard
          key={instance.id}
          instance={instance}
          provider={providers.data?.find((provider) => provider.id === instance.providerId)}
        />
      ))}
    </section>
  );
}

function CheckResult({ check, error }: { readonly check: ConnectionCheck | undefined; readonly error: unknown }) {
  const { t } = useTranslation('models');
  if (error) {
    return (
      <MessageBar intent="error">
        <MessageBarBody>{t('instances.failed', { message: messageOf(error) })}</MessageBarBody>
      </MessageBar>
    );
  }

  if (!check) {
    return null;
  }

  return (
    <MessageBar intent={check.succeeded ? 'success' : 'error'}>
      <MessageBarBody>
        {check.succeeded
          ? t('instances.checked', { milliseconds: Math.round(Number(check.latencyMilliseconds ?? 0)) })
          : t('instances.failed', { message: check.message ?? '' })}
      </MessageBarBody>
    </MessageBar>
  );
}

/** The balance of an instance's account, shown only when its provider says what it is (FR-MOD-015). */
function Balance({ instance }: { readonly instance: string }) {
  const { t } = useTranslation('models');
  const balance = useInstanceBalance(instance);
  return balance.data?.supported && balance.data.amount !== null && balance.data.amount !== undefined ? (
    <Text>
      {t('instances.balance', {
        amount: Number(balance.data.amount).toFixed(2),
        currency: balance.data.currency ?? '',
      })}
    </Text>
  ) : null;
}

function InstanceCard({
  instance,
  provider,
}: {
  readonly instance: ProviderInstance;
  readonly provider: ModelProvider | undefined;
}) {
  const { t } = useTranslation('models');
  const styles = useStyles();
  const check = useCheckInstance();
  const remove = useDeleteInstance();
  const [editing, setEditing] = useState(false);
  const [removing, setRemoving] = useState(false);
  const headingId = `instance-${instance.id}`;
  return (
    <Card aria-labelledby={headingId}>
      <CardHeader
        header={
          <Title3 as="h3" id={headingId}>
            {instance.name}
          </Title3>
        }
        description={<Text>{t('instances.of', { provider: provider?.displayName ?? instance.providerId })}</Text>}
      />
      {instance.baseUrl ? <Text>{t('instances.baseUrl', { url: instance.baseUrl })}</Text> : null}
      {instance.credentialHint ? <Text>{t('instances.key', { hint: instance.credentialHint })}</Text> : null}
      <Balance instance={instance.id} />
      <div className={styles.actions}>
        <Button
          disabled={check.isPending}
          onClick={() => {
            check.mutate(instance.id);
          }}
        >
          {t('instances.check')}
        </Button>
        {provider ? (
          <Button
            onClick={() => {
              setEditing(true);
            }}
          >
            {t('instances.edit')}
          </Button>
        ) : null}
        <Button
          onClick={() => {
            setRemoving(true);
          }}
        >
          {t('instances.remove')}
        </Button>
      </div>
      <div aria-live="polite">
        <CheckResult check={check.data} error={check.error} />
      </div>
      <ModelList instance={instance} />
      {editing && provider ? (
        <InstanceDialog
          provider={provider}
          instance={instance}
          onClose={() => {
            setEditing(false);
          }}
        />
      ) : null}
      <ConfirmDialog
        open={removing}
        title={t('instances.removeTitle')}
        message={t('instances.removeMessage', { name: instance.name })}
        confirmLabel={t('instances.remove')}
        busy={remove.isPending}
        onCancel={() => {
          setRemoving(false);
        }}
        onConfirm={() => {
          remove.mutate(instance.id, {
            onSettled: () => {
              setRemoving(false);
            },
          });
        }}
      />
    </Card>
  );
}

function ModelList({ instance }: { readonly instance: ProviderInstance }) {
  const { t } = useTranslation('models');
  const styles = useStyles();
  const models = useInstanceModels(instance.id);
  const toggle = useSetModelEnabled(instance.id);
  const remove = useRemoveManualModel(instance.id);
  const [trying, setTrying] = useState<InstanceModel | undefined>();
  const [adding, setAdding] = useState(false);
  if (models.error) {
    return <ErrorState title={t('models.error')} error={models.error} />;
  }

  // The source is a code (FR-MOD-005…007); an unknown one is shown as it is.
  const sourceLabel = (source: string) =>
    source === 'discovered'
      ? t('models.sources.discovered')
      : source === 'preset'
        ? t('models.sources.preset')
        : source === 'manual'
          ? t('models.sources.manual')
          : source;

  return (
    <section className={styles.section} aria-label={t('models.title', { name: instance.name })}>
      {models.data?.length === 0 ? <EmptyState title={t('models.none')} /> : null}
      {(models.data ?? []).length > 0 ? (
        <DataGrid<InstanceModel>
          label={t('models.title', { name: instance.name })}
          items={models.data ?? []}
          rowKey={(model) => model.reference}
          columns={[
            { key: 'name', header: t('models.name'), render: (model) => model.name },
            {
              key: 'capabilities',
              header: t('models.capabilities'),
              render: (model) => <Badges items={model.capabilities} />,
            },
            {
              key: 'source',
              header: t('models.source'),
              render: (model) => {
                const source = sourceLabel(model.source);
                return model.stale ? t('models.stale', { source }) : source;
              },
            },
            {
              key: 'enabled',
              header: t('models.enabled'),
              render: (model) => (
                <Switch
                  aria-label={t('models.enable', { name: model.name })}
                  checked={model.enabled}
                  onChange={(_, data) => {
                    toggle.mutate({ name: model.name, enabled: data.checked });
                  }}
                />
              ),
            },
            {
              key: 'actions',
              header: t('models.actions'),
              render: (model) => (
                <span className={styles.actions}>
                  {model.enabled && playgroundKinds(model).length > 0 ? (
                    <Button
                      onClick={() => {
                        setTrying(model);
                      }}
                    >
                      {t('models.try')}
                    </Button>
                  ) : null}
                  {model.source === 'manual' ? (
                    <Button
                      onClick={() => {
                        remove.mutate(model.name);
                      }}
                    >
                      {t('models.remove')}
                    </Button>
                  ) : null}
                </span>
              ),
            },
          ]}
        />
      ) : null}
      <div>
        <Button
          onClick={() => {
            setAdding(true);
          }}
        >
          {t('models.add')}
        </Button>
      </div>
      {adding ? (
        <ManualModelDialog
          instance={instance}
          onClose={() => {
            setAdding(false);
          }}
        />
      ) : null}
      {trying ? (
        <ModelPlaygroundDialog
          model={trying}
          onClose={() => {
            setTrying(undefined);
          }}
        />
      ) : null}
    </section>
  );
}

const capabilityFields = [
  'chat',
  'embedding',
  'vision',
  'tools',
  'streaming',
  'rerank',
  'speech-to-text',
  'text-to-speech',
] as const;

function ManualModelDialog({
  instance,
  onClose,
}: {
  readonly instance: ProviderInstance;
  readonly onClose: () => void;
}) {
  const { t } = useTranslation('models');
  const add = useAddManualModel(instance.id);
  const [missing, setMissing] = useState(false);
  const schema: FormSchema = {
    type: 'object',
    properties: {
      name: { type: 'string', title: t('models.modelName') },
      ...Object.fromEntries(capabilityFields.map((name) => [name, { type: 'boolean', title: t(`models.${name}`) }])),
      contextWindow: { type: 'integer', title: t('models.contextWindow'), minimum: 1 },
      maxOutputTokens: { type: 'integer', title: t('models.maxOutputTokens'), minimum: 1 },
      embeddingDimensions: { type: 'integer', title: t('models.embeddingDimensions'), minimum: 1 },
    },
    required: ['name', 'contextWindow'],
  };

  return (
    <Dialog
      open
      onOpenChange={(_, data) => {
        if (!data.open) onClose();
      }}
    >
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{t('models.addTitle', { name: instance.name })}</DialogTitle>
          <DialogContent>
            {missing ? (
              <ErrorState
                title={t('models.addTitle', { name: instance.name })}
                message={t('models.capabilityRequired')}
              />
            ) : null}
            {add.error ? <ErrorState title={t('models.error')} error={add.error} /> : null}
            <SchemaForm
              schema={schema}
              submitLabel={t('models.addSubmit')}
              busy={add.isPending}
              errors={fieldErrors(add.error)}
              onSubmit={(model) => {
                const capabilities = capabilityFields.filter((name) => model[name] === true);
                setMissing(capabilities.length === 0);
                if (capabilities.length === 0) {
                  return;
                }

                add.mutate(
                  {
                    name: String(model.name),
                    capabilities,
                    contextWindow: Number(model.contextWindow),
                    maxOutputTokens: typeof model.maxOutputTokens === 'number' ? model.maxOutputTokens : null,
                    embeddingDimensions:
                      typeof model.embeddingDimensions === 'number' ? model.embeddingDimensions : null,
                  },
                  { onSuccess: onClose },
                );
              }}
            />
          </DialogContent>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
