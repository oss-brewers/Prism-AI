// Run an app from Studio (design 12, section 6.5: POST /apps/{app}/runs): its input as a message and, where its live version declares a form
// on its Start node (the app's `input`, design 04, section 5.3), that form's fields, each by its type and sent as a value of `input.fields`
// under its name; an app with no declared form takes its fields as JSON. Then the run's events followed as they come (L09, section 4), its
// answer, and a link to the run. The server takes any member the app is open to (L07, section 8). A run's input carries no file (its body is
// a text and the fields), so a field of type file is left out, and the form says so.
import { useQueryClient } from '@tanstack/react-query';
import { PlayRegular, StopRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink } from 'react-router';
import { buildRequest } from '@/api/client';
import { areaKey } from '@/api/keys';
import type { AppInput, AppInputField } from '@/api/apps';
import type { App } from '@/api/pending';
import { isActive } from '@/lib/runState';
import { useRequiredWorkspace } from '@/lib/session';
import { useRunStream } from '@/lib/useRunStream';
import { WideDialog } from '@/ui/Dialogs';
import { MarkdownView } from '@/ui/MarkdownView';
import { Button, Caption1, Checkbox, Field, Input, makeStyles, Select, Subtitle2, Text, Textarea, tokens } from '@/ui/primitives';
import { asStatus, StatusBadge } from '@/ui/StatusBadge';
import { ErrorState } from '@/ui/States';

const useStyles = makeStyles({
  layout: { display: 'grid', gap: tokens.spacingHorizontalXL, gridTemplateColumns: 'repeat(auto-fit, minmax(320px, 1fr))', alignItems: 'start' },
  column: { display: 'grid', gap: tokens.spacingVerticalM },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
  nodes: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXXS },
  answer: { backgroundColor: tokens.colorNeutralBackground2, padding: tokens.spacingHorizontalM, borderRadius: tokens.borderRadiusMedium, minHeight: '80px' },
  fields: { display: 'grid', gap: tokens.spacingVerticalM, border: 0, padding: 0, margin: 0, minWidth: 0 },
  code: { fontFamily: tokens.fontFamilyMonospace },
});

/** What the person gave each field: text as typed, a boolean as ticked. */
type Values = Record<string, string | boolean>;

const errorOf = (message: string | undefined) => (message ? { validationMessage: message, validationState: 'error' as const } : {});

/** The form's values as a run's `input.fields`: each as its field's type, a field left empty left out, a file never sent; with what is
 *  wrong by field, as a key of the words and nothing when all is well. The server checks the same (the Start node), and is the judge. */
export function fieldsOf(form: readonly AppInputField[], values: Values): { sent: Record<string, unknown>; problems: Record<string, 'required' | 'notNumber' | 'notJson'> } {
  const sent: Record<string, unknown> = {};
  const problems: Record<string, 'required' | 'notNumber' | 'notJson'> = {};
  for (const field of form) {
    if (field.type === 'file') continue;
    if (field.type === 'boolean') { sent[field.name] = values[field.name] === true; continue; }
    const raw = String(values[field.name] ?? '');
    // A text may be spaces only; every other type has nothing to read in them.
    const given = field.type === 'text' || field.type === 'paragraph' ? raw : raw.trim();
    if (given.trim() === '') {
      if (field.required) problems[field.name] = 'required';
    } else if (field.type === 'number') {
      if (/^[-+]?(\d+\.?\d*|\.\d+)([eE][-+]?\d+)?$/.test(given)) sent[field.name] = Number(given);
      else problems[field.name] = 'notNumber';
    } else if (field.type === 'json') {
      try { sent[field.name] = JSON.parse(given) as unknown; } catch { problems[field.name] = 'notJson'; }
    } else {
      sent[field.name] = given;
    }
  }
  return { sent, problems };
}

function FormField({ field, value, error, onChange }: { field: AppInputField; value: string | boolean | undefined; error: string | undefined; onChange: (value: string | boolean) => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const label = field.label ?? field.name;
  const text = typeof value === 'string' ? value : '';
  if (field.type === 'file') {
    return (
      <div role="note">
        <Text weight="semibold" block>{label}</Text>
        <Caption1 block>{t(field.required ? 'apps.run.fileRequired' : 'apps.run.fileLeftOut')}</Caption1>
      </div>
    );
  }
  if (field.type === 'boolean') {
    return (
      <Field {...(field.description ? { hint: field.description } : {})}>
        <Checkbox label={label} checked={value === true} onChange={(_, d) => onChange(d.checked === true)} />
      </Field>
    );
  }
  return (
    <Field label={label} required={field.required} {...(field.description ? { hint: field.description } : {})} {...errorOf(error)}>
      {field.type === 'dropdown' ? (
        <Select value={text} onChange={(_, d) => onChange(d.value)}>
          <option value="">{t('apps.run.choose')}</option>
          {field.options.map((o) => <option key={o} value={o}>{o}</option>)}
        </Select>
      ) : field.type === 'paragraph' ? <Textarea value={text} rows={3} onChange={(_, d) => onChange(d.value)} />
        : field.type === 'json' ? <Textarea value={text} rows={4} className={styles.code} spellCheck={false} onChange={(_, d) => onChange(d.value)} />
          : <Input value={text} {...(field.type === 'number' ? { inputMode: 'decimal' as const } : {})} onChange={(_, d) => onChange(d.value)} />}
    </Field>
  );
}

/** The kinds of app a person runs from its page: the others have their own page (chat, search). */
export function canRunFromPage(app: App): boolean {
  return app.kind !== 'chat' && app.kind !== 'search';
}

export function RunAppDialog({ app, onClose }: { app: App & { input?: AppInput }; onClose: () => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const ws = useRequiredWorkspace().slug;
  const [text, setText] = useState('');
  const [fields, setFields] = useState('');
  // The form the live version declares; without one the fields are written as JSON.
  const form = app.input?.fields ?? null;
  const [values, setValues] = useState<Values>({});
  const [errors, setErrors] = useState<Record<string, string>>({});
  const stream = useRunStream((runId, lastEventId) => buildRequest(`/api/v1/workspaces/${encodeURIComponent(ws)}/runs/${encodeURIComponent(runId)}/events`, {
    headers: { Accept: 'text/event-stream', ...(lastEventId ? { 'Last-Event-ID': lastEventId } : {}) },
  }));
  const s = stream.state;
  const running = isActive(s);

  const start = () => {
    const next: Record<string, string> = {};
    if (text.trim() === '') next.text = t('apps.run.textRequired');
    let parsed: Record<string, unknown> | undefined;
    if (form) {
      const read = fieldsOf(form, values);
      for (const field of form) {
        const problem = read.problems[field.name];
        if (problem) next[`fields.${field.name}`] = t(`apps.run.problem.${problem}`, { label: field.label ?? field.name });
      }
      if (Object.keys(read.sent).length > 0) parsed = read.sent;
    } else if (fields.trim() !== '') {
      try {
        const value = JSON.parse(fields) as unknown;
        if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new Error('not an object');
        parsed = value as Record<string, unknown>;
      } catch {
        next.fields = t('apps.triggers.fieldsInvalid');
      }
    }
    setErrors(next);
    if (Object.keys(next).length > 0) return;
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
          <Field label={t('apps.triggers.message')} required hint={t('apps.run.textHint')} {...errorOf(errors.text)}>
            <Textarea value={text} rows={4} onChange={(_, d) => { setText(d.value); setErrors({}); }} />
          </Field>
          {form ? (
            <fieldset className={styles.fields}>
              <legend><Subtitle2 as="h3">{t('apps.run.form')}</Subtitle2></legend>
              <Caption1 className={styles.muted}>{t('apps.run.formOf', { version: app.input!.version })}</Caption1>
              {form.map((field) => (
                <FormField key={field.name} field={field} value={values[field.name]} error={errors[`fields.${field.name}`]}
                  onChange={(value) => { setValues((v) => ({ ...v, [field.name]: value })); setErrors({}); }} />
              ))}
            </fieldset>
          ) : (
            <Field label={t('apps.triggers.fields')} hint={t('apps.run.fieldsHint')} {...errorOf(errors.fields)}>
              <Textarea value={fields} rows={5} onChange={(_, d) => { setFields(d.value); setErrors({}); }} spellCheck={false} />
            </Field>
          )}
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
