import {
  Button,
  Checkbox,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Dropdown,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Option,
  Spinner,
  Text,
  Title2,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import { useSessionStore } from '@/api/client';
import { messageOf } from '@/api/hooks';
import { useAgent, useWebhookCalls, useWebhooks, webhookCommands, type Webhook } from '@/api/agents';
import { currentFormat } from '@/i18n/format';

const useStyles = makeStyles({
  page: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalL, maxWidth: '960px' },
  form: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    padding: tokens.spacingHorizontalM,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'flex-end', flexWrap: 'wrap' },
  list: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
    margin: 0,
    padding: 0,
    listStyle: 'none',
  },
  code: { fontFamily: tokens.fontFamilyMonospace, wordBreak: 'break-all' },
  table: {
    borderCollapse: 'collapse',
    width: '100%',
    '& td, & th': { textAlign: 'start', padding: tokens.spacingHorizontalXS },
  },
});

const methods = ['GET', 'POST', 'PUT', 'PATCH', 'DELETE'] as const;
const schemes = ['none', 'token', 'basic', 'hmac', 'jwt'] as const;
const responseModes = ['accepted', 'final'] as const;

/** The address that calls a webhook: its path under the API's own address. */
export function webhookUrl(webhook: Pick<Webhook, 'path'>): string {
  return `${globalThis.location.origin}${webhook.path.startsWith('/') ? '' : '/'}${webhook.path}`;
}

function CallLog({ agent, webhook }: { readonly agent: string; readonly webhook: string }) {
  const styles = useStyles();
  const { t } = useTranslation('agents');
  const calls = useWebhookCalls(agent, webhook);
  if (!calls.data) {
    return <Spinner size="tiny" label={t('triggers.loadingCalls')} />;
  }

  if (calls.data.length === 0) {
    return <Text>{t('triggers.noCalls')}</Text>;
  }

  return (
    <table className={styles.table} aria-label={t('triggers.calls')}>
      <thead>
        <tr>
          <th>{t('triggers.callAt')}</th>
          <th>{t('triggers.callMethod')}</th>
          <th>{t('triggers.callStatus')}</th>
          <th>{t('triggers.callOutcome')}</th>
        </tr>
      </thead>
      <tbody>
        {calls.data.map((call, index) => (
          <tr key={`${call.at}-${String(index)}`}>
            <td>{currentFormat().dateTime(call.at)}</td>
            <td>{call.method}</td>
            <td>{String(call.status)}</td>
            <td>{call.outcome}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

/**
 * The webhooks of an agent (FR-AGT-050): each with its address, its methods and its security scheme; a new one, or one
 * rotated, shows its secret once; rotating and revoking ask first; the latest calls are listed.
 */
export function TriggersPage() {
  const styles = useStyles();
  const { t } = useTranslation('agents');
  const { agentId = '' } = useParams();
  const workspace = useSessionStore((state) => state.workspace);
  const queryClient = useQueryClient();
  const agent = useAgent(agentId);
  const webhooks = useWebhooks(agentId);
  const [chosen, setChosen] = useState<string[]>(['POST']);
  const [security, setSecurity] = useState<string>('token');
  const [header, setHeader] = useState('');
  const [username, setUsername] = useState('');
  const [responseMode, setResponseMode] = useState<string>('accepted');
  const [secret, setSecret] = useState<{ url: string; secret: string } | undefined>();
  const [confirm, setConfirm] = useState<{ action: 'rotate' | 'revoke'; webhook: Webhook } | undefined>();
  const [calls, setCalls] = useState<string | undefined>();
  const [error, setError] = useState<string | undefined>();

  const refresh = () =>
    queryClient.invalidateQueries({ queryKey: ['agents', workspace ?? 'personal', agentId, 'webhooks'] });

  const create = async () => {
    setError(undefined);
    try {
      const created = await webhookCommands.create(agentId, {
        methods: chosen,
        security,
        responseMode,
        ...(header ? { header } : {}),
        ...(username ? { username } : {}),
      });
      setSecret(created.secret ? { url: webhookUrl(created.webhook), secret: created.secret } : undefined);
      await refresh();
    } catch (failure) {
      setError(messageOf(failure));
    }
  };

  const confirmed = async () => {
    if (!confirm) {
      return;
    }

    const { action, webhook } = confirm;
    setConfirm(undefined);
    try {
      if (action === 'rotate') {
        const rotated = await webhookCommands.rotate(agentId, webhook.id);
        setSecret(rotated.secret ? { url: webhookUrl(rotated.webhook), secret: rotated.secret } : undefined);
      } else {
        await webhookCommands.revoke(agentId, webhook.id);
      }

      await refresh();
    } catch (failure) {
      setError(messageOf(failure));
    }
  };

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('triggers.title', { name: agent.data?.name ?? '' })}</Title2>
      {secret ? (
        <MessageBar intent="warning">
          <MessageBarBody>
            <Text block>{t('triggers.secretOnce')}</Text>
            <Text block className={styles.code}>
              {secret.url}
            </Text>
            <Text block className={styles.code} aria-label={t('triggers.secret')}>
              {secret.secret}
            </Text>
          </MessageBarBody>
          <Button
            onClick={() => {
              setSecret(undefined);
            }}
          >
            {t('triggers.secretSaved')}
          </Button>
        </MessageBar>
      ) : null}
      {error ? <Text role="alert">{error}</Text> : null}
      <section className={styles.form} aria-label={t('triggers.new')}>
        <Text weight="semibold">{t('triggers.new')}</Text>
        <div className={styles.row} role="group" aria-label={t('triggers.methods')}>
          {methods.map((method) => (
            <Checkbox
              key={method}
              label={method}
              checked={chosen.includes(method)}
              onChange={(_, data) => {
                setChosen((current) =>
                  data.checked === true ? [...current, method] : current.filter((item) => item !== method),
                );
              }}
            />
          ))}
        </div>
        <div className={styles.row}>
          <Field label={t('triggers.security')}>
            <Dropdown
              value={t(`triggers.schemes.${security}` as 'triggers.schemes.none')}
              selectedOptions={[security]}
              onOptionSelect={(_, data) => {
                setSecurity(data.optionValue ?? 'none');
              }}
            >
              {schemes.map((scheme) => (
                <Option key={scheme} value={scheme}>
                  {t(`triggers.schemes.${scheme}`)}
                </Option>
              ))}
            </Dropdown>
          </Field>
          {security === 'token' || security === 'hmac' ? (
            <Field label={t('triggers.header')}>
              <Input
                value={header}
                onChange={(_, data) => {
                  setHeader(data.value);
                }}
              />
            </Field>
          ) : null}
          {security === 'basic' ? (
            <Field label={t('triggers.username')}>
              <Input
                value={username}
                onChange={(_, data) => {
                  setUsername(data.value);
                }}
              />
            </Field>
          ) : null}
          <Field label={t('triggers.responseMode')}>
            <Dropdown
              value={t(`triggers.modes.${responseMode}` as 'triggers.modes.accepted')}
              selectedOptions={[responseMode]}
              onOptionSelect={(_, data) => {
                setResponseMode(data.optionValue ?? 'accepted');
              }}
            >
              {responseModes.map((mode) => (
                <Option key={mode} value={mode}>
                  {t(`triggers.modes.${mode}`)}
                </Option>
              ))}
            </Dropdown>
          </Field>
        </div>
        <div>
          <Button appearance="primary" disabled={chosen.length === 0} onClick={() => void create()}>
            {t('triggers.create')}
          </Button>
        </div>
      </section>
      {webhooks.data?.length === 0 ? <Text>{t('triggers.none')}</Text> : null}
      <ul className={styles.list} aria-label={t('triggers.list')}>
        {(webhooks.data ?? []).map((webhook) => (
          <li key={webhook.id} className={styles.form}>
            <Text className={styles.code}>{webhookUrl(webhook)}</Text>
            <Text>
              {t('triggers.summary', {
                methods: webhook.methods.join(', '),
                security: t(`triggers.schemes.${webhook.security}` as 'triggers.schemes.none'),
              })}
            </Text>
            <div className={styles.row}>
              <Button
                onClick={() => {
                  setConfirm({ action: 'rotate', webhook });
                }}
              >
                {t('triggers.rotate')}
              </Button>
              <Button
                onClick={() => {
                  setConfirm({ action: 'revoke', webhook });
                }}
              >
                {t('triggers.revoke')}
              </Button>
              <Button
                onClick={() => {
                  setCalls((current) => (current === webhook.id ? undefined : webhook.id));
                }}
              >
                {calls === webhook.id ? t('triggers.hideCalls') : t('triggers.showCalls')}
              </Button>
            </div>
            {calls === webhook.id ? <CallLog agent={agentId} webhook={webhook.id} /> : null}
          </li>
        ))}
      </ul>
      <Dialog
        open={confirm !== undefined}
        onOpenChange={(_, data) => {
          if (!data.open) {
            setConfirm(undefined);
          }
        }}
      >
        <DialogSurface>
          <DialogBody>
            <DialogTitle>
              {confirm?.action === 'rotate' ? t('triggers.rotateTitle') : t('triggers.revokeTitle')}
            </DialogTitle>
            <DialogContent>
              {confirm?.action === 'rotate' ? t('triggers.rotateText') : t('triggers.revokeText')}
            </DialogContent>
            <DialogActions>
              <Button appearance="primary" onClick={() => void confirmed()}>
                {confirm?.action === 'rotate' ? t('triggers.rotate') : t('triggers.revoke')}
              </Button>
              <Button
                onClick={() => {
                  setConfirm(undefined);
                }}
              >
                {t('triggers.cancel')}
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
    </main>
  );
}
