import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Input,
  Switch,
  Text,
  Textarea,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { publishingCommands, usePublishing, type IssuedEmbedToken } from '@/api/agents';
import { useSessionStore } from '@/api/client';
import { messageOf } from '@/api/hooks';

const useStyles = makeStyles({
  content: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, flexWrap: 'wrap' },
  code: {
    fontFamily: tokens.fontFamilyMonospace,
    fontSize: tokens.fontSizeBase200,
    whiteSpace: 'pre-wrap',
    wordBreak: 'break-all',
  },
});

/** What the widget's script tag carries. */
export interface SnippetSettings {
  readonly agent: string;
  readonly token: string;
  readonly title?: string;
  readonly width?: string;
  readonly height?: string;
}

/** The snippet a page embeds the agent with: the widget's script, which frames the agent's public page. */
export function embedSnippet(settings: SnippetSettings, origin = globalThis.location.origin): string {
  const attributes = [
    `src="${origin}/embed/v1.js"`,
    `data-agent="${settings.agent}"`,
    `data-token="${settings.token}"`,
    ...(settings.title ? [`data-title="${settings.title.replaceAll('"', '&quot;')}"`] : []),
    ...(settings.width ? [`data-width="${settings.width}"`] : []),
    ...(settings.height ? [`data-height="${settings.height}"`] : []),
    'async',
  ];
  return `<script ${attributes.join(' ')}></script>`;
}

/** The origins a person typed, one a line, without the blank ones and a closing slash. */
export function originsOf(text: string): string[] {
  return text
    .split(/\s+/)
    .map((origin) => origin.trim().replace(/\/+$/, ''))
    .filter((origin) => origin.length > 0);
}

interface EmbedDialogProps {
  readonly agentId: string;
  readonly open: boolean;
  readonly onClose: () => void;
}

/**
 * Embeds a published agent in a page (FR-AGT-053): opens its public page, issues an embed token for the origins of the
 * pages that embed it, and gives the snippet, which follows the title and the size chosen. A token is shown once and
 * may be revoked.
 */
export function EmbedDialog({ agentId, open, onClose }: EmbedDialogProps) {
  const styles = useStyles();
  const { t } = useTranslation('agents');
  const workspace = useSessionStore((state) => state.workspace);
  const queryClient = useQueryClient();
  const publishing = usePublishing(agentId);
  const [origins, setOrigins] = useState('');
  const [days, setDays] = useState('30');
  const [title, setTitle] = useState('');
  const [width, setWidth] = useState('400px');
  const [height, setHeight] = useState('600px');
  const [issued, setIssued] = useState<IssuedEmbedToken | undefined>();
  const [error, setError] = useState<string | undefined>();
  const isPublic = publishing.data?.public === true;

  const setPublic = async (value: boolean) => {
    setError(undefined);
    try {
      await publishingCommands.set(agentId, { public: value, exposeInputs: publishing.data?.exposeInputs ?? false });
      await queryClient.invalidateQueries({ queryKey: ['agents', workspace ?? 'personal', agentId, 'publishing'] });
    } catch (failure) {
      setError(messageOf(failure));
    }
  };

  const issue = async () => {
    setError(undefined);
    try {
      const expires = new Date(Date.now() + Number.parseInt(days, 10) * 24 * 60 * 60 * 1000).toISOString();
      setIssued(await publishingCommands.issue(agentId, originsOf(origins), expires));
    } catch (failure) {
      setError(messageOf(failure));
    }
  };

  const revoke = async () => {
    if (issued) {
      await publishingCommands.revoke(agentId, issued.id);
      setIssued(undefined);
    }
  };

  return (
    <Dialog
      open={open}
      onOpenChange={(_, data) => {
        if (!data.open) {
          onClose();
        }
      }}
    >
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{t('embed.title')}</DialogTitle>
          <DialogContent className={styles.content}>
            <Switch
              label={t('embed.public')}
              checked={isPublic}
              disabled={!publishing.data}
              onChange={(_, data) => void setPublic(data.checked)}
            />
            <Field label={t('embed.origins')} hint={t('embed.originsHint')}>
              <Textarea
                value={origins}
                onChange={(_, data) => {
                  setOrigins(data.value);
                }}
              />
            </Field>
            <div className={styles.row}>
              <Field label={t('embed.days')}>
                <Input
                  type="number"
                  min={1}
                  value={days}
                  onChange={(_, data) => {
                    setDays(data.value);
                  }}
                />
              </Field>
              <Field label={t('embed.widgetTitle')}>
                <Input
                  value={title}
                  onChange={(_, data) => {
                    setTitle(data.value);
                  }}
                />
              </Field>
              <Field label={t('embed.width')}>
                <Input
                  value={width}
                  onChange={(_, data) => {
                    setWidth(data.value);
                  }}
                />
              </Field>
              <Field label={t('embed.height')}>
                <Input
                  value={height}
                  onChange={(_, data) => {
                    setHeight(data.value);
                  }}
                />
              </Field>
            </div>
            {isPublic ? null : <Text>{t('embed.notPublic')}</Text>}
            {error ? <Text role="alert">{error}</Text> : null}
            {issued ? (
              <section aria-label={t('embed.snippet')}>
                <Text block>{t('embed.once')}</Text>
                <pre className={styles.code} data-testid="embed-snippet">
                  {embedSnippet({ agent: agentId, token: issued.token, title, width, height })}
                </pre>
                <Button onClick={() => void revoke()}>{t('embed.revoke')}</Button>
              </section>
            ) : null}
          </DialogContent>
          <DialogActions>
            <Button
              appearance="primary"
              disabled={!isPublic || originsOf(origins).length === 0 || !(Number.parseInt(days, 10) > 0)}
              onClick={() => void issue()}
            >
              {t('embed.issue')}
            </Button>
            <Button onClick={onClose}>{t('embed.close')}</Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
