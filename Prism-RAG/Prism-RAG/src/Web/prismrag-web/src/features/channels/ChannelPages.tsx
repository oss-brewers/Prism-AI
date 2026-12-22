import {
  Badge,
  Button,
  Dropdown,
  Field,
  Input,
  Option,
  Text,
  Title2,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, useNavigate, useParams } from 'react-router';

import { useAgents } from '@/api/agents';
import { useAssistants } from '@/api/assistants';
import {
  channelCommands,
  useChannel,
  useChannelPlugins,
  useChannels,
  type Channel,
  type ChannelPlugin,
} from '@/api/channels';
import { useSessionStore } from '@/api/client';
import { messageOf } from '@/api/hooks';
import { SchemaForm, type FormSchema } from '@/components/SchemaForm';

const useStyles = makeStyles({
  page: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalL, maxWidth: '960px' },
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
});

/** Where a channel stands, as a badge: off, idle (a webhook channel), connected, reconnecting, or failed. */
function RuntimeBadge({ channel }: { readonly channel: Channel }) {
  const { t } = useTranslation('settings');
  if (!channel.enabled) {
    return <Badge appearance="tint">{t('channels.state.off')}</Badge>;
  }

  const state = channel.runtime.state;
  const color = state === 'connected' || state === 'idle' ? 'success' : state === 'reconnecting' ? 'warning' : 'danger';
  return (
    <Badge appearance="tint" color={color}>
      {t(`channels.state.${state as 'idle' | 'connected' | 'reconnecting' | 'failed'}`)}
    </Badge>
  );
}

/** Whether a platform's schema has fields of its own for its secrets, which make the single secret field unneeded. */
function hasSecretFields(schema: unknown): boolean {
  const properties = (schema as { properties?: Record<string, { format?: string }> } | undefined)?.properties ?? {};
  return Object.values(properties).some((field) => field.format === 'secret');
}

/** The assistant or agent a channel answers with. */
function TargetFields({
  kind,
  target,
  onKind,
  onTarget,
}: {
  readonly kind: string;
  readonly target: string;
  readonly onKind: (kind: string) => void;
  readonly onTarget: (target: string) => void;
}) {
  const { t } = useTranslation('settings');
  const assistants = useAssistants();
  const agents = useAgents('', undefined);
  const options =
    kind === 'agent'
      ? (agents.data ?? []).map((item) => ({ id: item.id, name: item.name }))
      : (assistants.data ?? []).map((item) => ({ id: item.id, name: item.name }));
  return (
    <div>
      <Field label={t('channels.targetKind')}>
        <Dropdown
          value={t(`channels.targets.${kind as 'assistant' | 'agent'}`)}
          selectedOptions={[kind]}
          onOptionSelect={(_, data) => {
            onKind(data.optionValue ?? 'assistant');
            onTarget('');
          }}
        >
          <Option value="assistant">{t('channels.targets.assistant')}</Option>
          <Option value="agent">{t('channels.targets.agent')}</Option>
        </Dropdown>
      </Field>
      <Field label={t('channels.target')}>
        <Dropdown
          value={options.find((item) => item.id === target)?.name ?? ''}
          selectedOptions={target ? [target] : []}
          onOptionSelect={(_, data) => {
            onTarget(data.optionValue ?? '');
          }}
        >
          {options.map((item) => (
            <Option key={item.id} value={item.id}>
              {item.name}
            </Option>
          ))}
        </Dropdown>
      </Field>
    </div>
  );
}

/**
 * The channels of the workspace (FR-CH-001, FR-CH-002): each with its platform and state, and a new one made: its
 * platform, the assistant or agent that answers, its secret, and the settings its platform's schema draws.
 */
export function ChannelListPage() {
  const styles = useStyles();
  const { t } = useTranslation('settings');
  const navigate = useNavigate();
  const channels = useChannels();
  const plugins = useChannelPlugins();
  const [plugin, setPlugin] = useState<ChannelPlugin | undefined>();
  const [name, setName] = useState('');
  const [kind, setKind] = useState('assistant');
  const [target, setTarget] = useState('');
  const [secret, setSecret] = useState('');
  const [error, setError] = useState<string | undefined>();

  const create = async (settings: Record<string, unknown>) => {
    setError(undefined);
    try {
      const created = await channelCommands.create({
        name: name.trim(),
        pluginId: plugin?.id ?? '',
        targetKind: kind,
        targetId: target,
        settings,
        ...(secret ? { secret } : {}),
      });
      if (created) {
        await navigate(`/channels/${created.id}`);
      }
    } catch (failure) {
      setError(messageOf(failure));
    }
  };

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('channels.title')}</Title2>
      <section className={styles.panel} aria-label={t('channels.list')}>
        {channels.data?.length === 0 ? <Text>{t('channels.none')}</Text> : null}
        <ul className={styles.list}>
          {channels.data?.map((item) => (
            <li key={item.id} className={styles.row}>
              <RouterLink to={`/channels/${item.id}`}>{item.name}</RouterLink>
              <Text>{item.pluginId}</Text>
              <RuntimeBadge channel={item} />
            </li>
          ))}
        </ul>
      </section>
      <section className={styles.panel} aria-label={t('channels.new')}>
        <Title3 as="h2">{t('channels.new')}</Title3>
        <Field label={t('channels.platform')}>
          <Dropdown
            value={plugin?.displayName ?? ''}
            selectedOptions={plugin ? [plugin.id] : []}
            onOptionSelect={(_, data) => {
              setPlugin(plugins.data?.find((item) => item.id === data.optionValue));
            }}
          >
            {plugins.data?.map((item) => (
              <Option key={item.id} value={item.id}>
                {item.displayName}
              </Option>
            ))}
          </Dropdown>
        </Field>
        {plugin ? (
          <>
            <Field label={t('channels.name')} required>
              <Input
                value={name}
                onChange={(_, data) => {
                  setName(data.value);
                }}
              />
            </Field>
            <TargetFields kind={kind} target={target} onKind={setKind} onTarget={setTarget} />
            {hasSecretFields(plugin.configSchema) ? null : (
              <Field label={t('channels.secret')} hint={t('channels.secretHint')}>
                <Input
                  type="password"
                  autoComplete="new-password"
                  value={secret}
                  onChange={(_, data) => {
                    setSecret(data.value);
                  }}
                />
              </Field>
            )}
            <SchemaForm
              key={plugin.id}
              schema={plugin.configSchema as FormSchema}
              submitLabel={t('channels.create')}
              onSubmit={(settings) => {
                void create(settings);
              }}
            />
          </>
        ) : null}
        {error ? <Text role="alert">{error}</Text> : null}
      </section>
    </main>
  );
}

/**
 * A channel (FR-CH-001, FR-CH-005, FR-CH-007): its platform, the address its platform sends webhooks to, its state and
 * last error, turned on and off, and deleted.
 */
export function ChannelDetailPage() {
  const styles = useStyles();
  const { t } = useTranslation('settings');
  const { channelId = '' } = useParams();
  const workspace = useSessionStore((state) => state.workspace);
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const channel = useChannel(channelId);
  const [error, setError] = useState<string | undefined>();
  const run = async (work: () => Promise<unknown>) => {
    setError(undefined);
    try {
      await work();
      await queryClient.invalidateQueries({ queryKey: ['channels', workspace ?? 'personal'] });
    } catch (failure) {
      setError(messageOf(failure));
    }
  };

  const data = channel.data;
  if (!data) {
    return (
      <main className={styles.page}>{channel.isError ? <Text role="alert">{t('channels.notFound')}</Text> : null}</main>
    );
  }

  return (
    <main className={styles.page}>
      <div className={styles.row}>
        <Title2 as="h1">{data.name}</Title2>
        <RuntimeBadge channel={data} />
      </div>
      <section className={styles.panel} aria-label={t('channels.connection')}>
        <Text>{t('channels.platformIs', { platform: data.pluginId })}</Text>
        <Text>
          {t('channels.answersWith', {
            kind: t(`channels.targets.${data.targetKind as 'assistant' | 'agent'}`),
            target: data.targetId,
          })}
        </Text>
        <Text>{t('channels.webhook', { address: `${window.location.origin}${data.webhookPath}` })}</Text>
        <Text>{data.groupMode === 'all' ? t('channels.groupAll') : t('channels.groupMention')}</Text>
        {data.runtime.lastError ? (
          <Text role="alert">{t('channels.lastError', { error: data.runtime.lastError })}</Text>
        ) : null}
        {data.hasSecret ? null : <Text>{t('channels.noSecret')}</Text>}
        <div className={styles.row}>
          <Button
            appearance="primary"
            onClick={() => {
              void run(() => channelCommands.enable(channelId, !data.enabled));
            }}
          >
            {data.enabled ? t('channels.disable') : t('channels.enable')}
          </Button>
          <Button
            appearance="subtle"
            onClick={() => {
              void run(async () => {
                await channelCommands.remove(channelId);
                await navigate('/channels');
              });
            }}
          >
            {t('channels.delete')}
          </Button>
        </div>
      </section>
      {error ? <Text role="alert">{error}</Text> : null}
    </main>
  );
}
