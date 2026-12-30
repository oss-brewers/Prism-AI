// Run an app from Studio (design 12, section 6.5: POST /apps/{app}/runs): its input as a message and, where the design reads a form, its
// fields as JSON; then the run's events followed as they come (L09, section 4), its answer, and a link to the run. The server takes any member
// the app is open to (L07, section 8). The API gives no schema of an app's input, so the fields are written as JSON.
import { useQueryClient } from '@tanstack/react-query';
import { PlayRegular, StopRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink } from 'react-router';
import { buildRequest } from '@/api/client';
import { areaKey } from '@/api/keys';
import type { App } from '@/api/pending';
import { isActive } from '@/lib/runState';
import { useRequiredWorkspace } from '@/lib/session';
import { useRunStream } from '@/lib/useRunStream';
import { WideDialog } from '@/ui/Dialogs';
import { MarkdownView } from '@/ui/MarkdownView';
import { Button, Caption1, Field, makeStyles, Subtitle2, Text, Textarea, tokens } from '@/ui/primitives';
import { asStatus, StatusBadge } from '@/ui/StatusBadge';
import { ErrorState } from '@/ui/States';

const useStyles = makeStyles({
  layout: { display: 'grid', gap: tokens.spacingHorizontalXL, gridTemplateColumns: 'repeat(auto-fit, minmax(320px, 1fr))', alignItems: 'start' },
  column: { display: 'grid', gap: tokens.spacingVerticalM },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
  nodes: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXXS },
  answer: { backgroundColor: tokens.colorNeutralBackground2, padding: tokens.spacingHorizontalM, borderRadius: tokens.borderRadiusMedium, minHeight: '80px' },
});

/** The kinds of app a person runs from its page: the others have their own page (chat, search). */
export function canRunFromPage(app: App): boolean {
  return app.kind !== 'chat' && app.kind !== 'search';
}

export function RunAppDialog({ app, onClose }: { app: App; onClose: () => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const ws = useRequiredWorkspace().slug;
  const [text, setText] = useState('');
  const [fields, setFields] = useState('');
  const [errors, setErrors] = useState<{ text?: string; fields?: string }>({});
  const stream = useRunStream((runId, lastEventId) => buildRequest(`/api/v1/workspaces/${encodeURIComponent(ws)}/runs/${encodeURIComponent(runId)}/events`, {
    headers: { Accept: 'text/event-stream', ...(lastEventId ? { 'Last-Event-ID': lastEventId } : {}) },
  }));
  const s = stream.state;
  const running = isActive(s);

  const start = () => {
    const next: { text?: string; fields?: string } = {};
    if (text.trim() === '') next.text = t('apps.run.textRequired');
    let parsed: Record<string, unknown> | undefined;
    if (fields.trim() !== '') {
      try {
        const value = JSON.parse(fields) as unknown;
        if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new Error('not an object');
        parsed = value as Record<string, unknown>;
      } catch {
        next.fields = t('apps.triggers.fieldsInvalid');
      }
    }
    setErrors(next);
    if (next.text || next.fields) return;
    const body = JSON.stringify({ input: { text, ...(parsed ? { fields: parsed } : {}) }, stream: true });
    stream.start(() => buildRequest(`/api/v1/workspaces/${encodeURIComponent(ws)}/apps/${encodeURIComponent(app.slug)}/runs`, {
      method: 'POST', headers: { 'Content-Type': 'application/json', Accept: 'text/event-stream' }, body,
    }));
  };

  const close = () => {
    if (s.runId) void client.invalidateQueries({ queryKey: areaKey(ws, 'runs') });
    onClose();
  };
  const nodes = Object.entries(s.nodes).sort(([, a], [, b]) => a.order - b.order);
  const status = s.status === 'idle' ? undefined : asStatus(s.status);

  return (
    <WideDialog open title={t('apps.run.title', { name: app.name })} onClose={close}>
      <div className={styles.layout}>
        <form className={styles.column} onSubmit={(e) => { e.preventDefault(); start(); }} aria-label={t('apps.run.input')} noValidate>
          <Field label={t('apps.triggers.message')} required hint={t('apps.run.textHint')} {...(errors.text ? { validationMessage: errors.text, validationState: 'error' as const } : {})}>
            <Textarea value={text} rows={4} onChange={(_, d) => { setText(d.value); setErrors({}); }} />
          </Field>
          <Field label={t('apps.triggers.fields')} hint={t('apps.run.fieldsHint')} {...(errors.fields ? { validationMessage: errors.fields, validationState: 'error' as const } : {})}>
            <Textarea value={fields} rows={5} onChange={(_, d) => { setFields(d.value); setErrors({}); }} spellCheck={false} />
          </Field>
          <div className={styles.row}>
            {running
              ? <Button icon={<StopRegular />} onClick={() => stream.stop()}>{t('apps.run.stopFollowing')}</Button>
              : <Button type="submit" appearance="primary" icon={<PlayRegular />}>{s.status === 'idle' ? t('apps.run.start') : t('apps.run.again')}</Button>}
          </div>
          {running && <Caption1 className={styles.muted}>{t('apps.run.stopNote')}</Caption1>}
        </form>
        <section className={styles.column} aria-label={t('apps.run.result')} aria-live="polite">
          <div className={styles.row}>
            <Subtitle2 as="h3">{t('apps.run.result')}</Subtitle2>
            {status && <StatusBadge status={status} />}
          </div>
          {s.status === 'idle' ? <Text className={styles.muted}>{t('apps.run.idle')}</Text> : (
            <>
              {s.runId && <RouterLink to={`/w/${ws}/runs/${s.runId}`} onClick={close}>{t('apps.run.open', { id: s.runId })}</RouterLink>}
              {nodes.length > 0 && (
                <ul className={styles.nodes} aria-label={t('apps.run.steps')}>
                  {nodes.map(([id, n]) => (
                    <li key={id} className={styles.row}>
                      <StatusBadge status={n.status === 'running' ? 'running' : n.status} />
                      <Text>{n.name ?? id}</Text>
                    </li>
                  ))}
                </ul>
              )}
              {s.content !== '' && <div className={styles.answer}><MarkdownView>{s.content}</MarkdownView></div>}
              {s.status === 'waiting' && <Text>{t('apps.run.waiting')}</Text>}
              {s.status === 'succeeded' && s.content === '' && <Text className={styles.muted}>{t('apps.run.noAnswer')}</Text>}
              {stream.failure ? <ErrorState error={stream.failure} compact />
                : s.error && <Text role="alert">{s.error.message || t('apps.run.failed', { code: s.error.code })}</Text>}
            </>
          )}
        </section>
      </div>
    </WideDialog>
  );
}
