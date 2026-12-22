import { Button, Dropdown, Field, Input, Option, Text, Title2, makeStyles, tokens } from '@fluentui/react-components';
import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { credentialCommands, mcpCommands, useMcpServers, useToolCredentials, type McpServerTest } from '@/api/agents';
import { useSessionStore } from '@/api/client';
import { messageOf } from '@/api/hooks';

const useStyles = makeStyles({
  page: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalL, maxWidth: '960px' },
  form: {
    display: 'flex',
    gap: tokens.spacingHorizontalS,
    alignItems: 'flex-end',
    flexWrap: 'wrap',
    padding: tokens.spacingHorizontalM,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  list: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    margin: 0,
    padding: 0,
    listStyle: 'none',
  },
  item: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
    padding: tokens.spacingHorizontalS,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
});

const transports = ['http', 'sse', 'stdio'] as const;

/**
 * The MCP servers of the workspace (FR-TOOL-010): register one by its address or its command, test it, which lists the
 * tools it offers, and remove it.
 */
export function McpServersPage() {
  const styles = useStyles();
  const { t } = useTranslation('agents');
  const workspace = useSessionStore((state) => state.workspace);
  const queryClient = useQueryClient();
  const servers = useMcpServers();
  const [name, setName] = useState('');
  const [transport, setTransport] = useState<string>('http');
  const [address, setAddress] = useState('');
  const [authorization, setAuthorization] = useState('');
  const [tested, setTested] = useState<Record<string, McpServerTest>>({});
  const [error, setError] = useState<string | undefined>();
  const refresh = () => queryClient.invalidateQueries({ queryKey: ['mcp-servers', workspace ?? 'personal'] });

  const register = async () => {
    setError(undefined);
    try {
      const [command, ...rest] = address.trim().split(/\s+/);
      await mcpCommands.create({
        name: name.trim(),
        transport,
        ...(transport === 'stdio' ? { command: command ?? '', arguments: rest } : { url: address.trim() }),
        ...(authorization ? { headers: { Authorization: authorization } } : {}),
      });
      setName('');
      setAddress('');
      setAuthorization('');
      await refresh();
    } catch (failure) {
      setError(messageOf(failure));
    }
  };

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('mcp.title')}</Title2>
      <section className={styles.form} aria-label={t('mcp.new')}>
        <Field label={t('mcp.name')}>
          <Input
            value={name}
            onChange={(_, data) => {
              setName(data.value);
            }}
          />
        </Field>
        <Field label={t('mcp.transport')}>
          <Dropdown
            value={transport}
            selectedOptions={[transport]}
            onOptionSelect={(_, data) => {
              setTransport(data.optionValue ?? 'http');
            }}
          >
            {transports.map((item) => (
              <Option key={item} value={item}>
                {item}
              </Option>
            ))}
          </Dropdown>
        </Field>
        <Field label={transport === 'stdio' ? t('mcp.command') : t('mcp.url')}>
          <Input
            value={address}
            onChange={(_, data) => {
              setAddress(data.value);
            }}
          />
        </Field>
        {transport === 'stdio' ? null : (
          <Field label={t('mcp.authorization')}>
            <Input
              type="password"
              autoComplete="new-password"
              value={authorization}
              onChange={(_, data) => {
                setAuthorization(data.value);
              }}
            />
          </Field>
        )}
        <Button
          appearance="primary"
          disabled={name.trim().length === 0 || address.trim().length === 0}
          onClick={() => void register()}
        >
          {t('mcp.register')}
        </Button>
      </section>
      {error ? <Text role="alert">{error}</Text> : null}
      {servers.data?.length === 0 ? <Text>{t('mcp.none')}</Text> : null}
      <ul className={styles.list} aria-label={t('mcp.list')}>
        {(servers.data ?? []).map((server) => {
          const result = tested[server.id];
          return (
            <li key={server.id} className={styles.item} aria-label={server.name}>
              <div className={styles.row}>
                <Text weight="semibold">{server.name}</Text>
                <Text>{server.transport}</Text>
                <Text>{server.url ?? [server.command, ...server.arguments].join(' ')}</Text>
              </div>
              <div className={styles.row}>
                <Button
                  onClick={() =>
                    void mcpCommands.test(server.id).then((answer) => {
                      setTested((current) => ({ ...current, [server.id]: answer }));
                    })
                  }
                >
                  {t('mcp.test')}
                </Button>
                <Button onClick={() => void mcpCommands.remove(server.id).then(refresh)}>{t('mcp.remove')}</Button>
              </div>
              {result?.succeeded === false ? (
                <Text role="alert">{t('mcp.failed', { error: result.error ?? '' })}</Text>
              ) : null}
              {result?.succeeded ? (
                <ul aria-label={t('mcp.tools', { name: server.name })}>
                  {result.tools.map((tool) => (
                    <li key={tool.name}>
                      {tool.name}
                      {tool.description ? ` — ${tool.description}` : ''}
                    </li>
                  ))}
                </ul>
              ) : null}
            </li>
          );
        })}
      </ul>
    </main>
  );
}

/** The tool credentials of the workspace (FR-TOOL-004): a value is written, replaced or removed, never shown. */
export function ToolCredentialsPage() {
  const styles = useStyles();
  const { t } = useTranslation('agents');
  const workspace = useSessionStore((state) => state.workspace);
  const queryClient = useQueryClient();
  const credentials = useToolCredentials();
  const [name, setName] = useState('');
  const [kind, setKind] = useState('api-key');
  const [value, setValue] = useState('');
  const [replacing, setReplacing] = useState<Record<string, string>>({});
  const [error, setError] = useState<string | undefined>();
  const refresh = () => queryClient.invalidateQueries({ queryKey: ['tool-credentials', workspace ?? 'personal'] });
  const run = async (action: () => Promise<unknown>) => {
    setError(undefined);
    try {
      await action();
      await refresh();
    } catch (failure) {
      setError(messageOf(failure));
    }
  };

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('credentials.title')}</Title2>
      <section className={styles.form} aria-label={t('credentials.new')}>
        <Field label={t('credentials.name')}>
          <Input
            value={name}
            onChange={(_, data) => {
              setName(data.value);
            }}
          />
        </Field>
        <Field label={t('credentials.kind')}>
          <Input
            value={kind}
            onChange={(_, data) => {
              setKind(data.value);
            }}
          />
        </Field>
        <Field label={t('credentials.value')}>
          <Input
            type="password"
            autoComplete="new-password"
            value={value}
            onChange={(_, data) => {
              setValue(data.value);
            }}
          />
        </Field>
        <Button
          appearance="primary"
          disabled={name.trim().length === 0 || value.length === 0}
          onClick={() =>
            void run(async () => {
              await credentialCommands.create({ name: name.trim(), kind: kind.trim(), value });
              setName('');
              setValue('');
            })
          }
        >
          {t('credentials.create')}
        </Button>
      </section>
      {error ? <Text role="alert">{error}</Text> : null}
      {credentials.data?.length === 0 ? <Text>{t('credentials.none')}</Text> : null}
      <ul className={styles.list} aria-label={t('credentials.list')}>
        {(credentials.data ?? []).map((credential) => (
          <li key={credential.id} className={styles.item} aria-label={credential.name}>
            <div className={styles.row}>
              <Text weight="semibold">{credential.name}</Text>
              <Text>{credential.kind}</Text>
            </div>
            <div className={styles.row}>
              <Field label={t('credentials.newValue')}>
                <Input
                  type="password"
                  autoComplete="new-password"
                  value={replacing[credential.id] ?? ''}
                  onChange={(_, data) => {
                    setReplacing((current) => ({ ...current, [credential.id]: data.value }));
                  }}
                />
              </Field>
              <Button
                disabled={(replacing[credential.id] ?? '').length === 0}
                onClick={() =>
                  void run(async () => {
                    await credentialCommands.update(credential.id, { value: replacing[credential.id] ?? '' });
                    setReplacing((current) => ({ ...current, [credential.id]: '' }));
                  })
                }
              >
                {t('credentials.replace')}
              </Button>
              <Button onClick={() => void run(() => credentialCommands.remove(credential.id))}>
                {t('credentials.remove')}
              </Button>
            </div>
          </li>
        ))}
      </ul>
    </main>
  );
}
