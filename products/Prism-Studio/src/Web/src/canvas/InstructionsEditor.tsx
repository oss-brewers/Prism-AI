// An agent's instructions in a wide editor (design 12, section 6.4): the text with the reference picker; drafting with the agent's model
// (POST /prompts:draft), whose suggestion is accepted, edited or discarded and saved only when accepted; and a try pane that sends a message to the saved draft.
// The field and the model's field are found by their schema's annotations.
import { ArrowMaximizeRegular, SendRegular, SparkleRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { isActive } from '@/lib/runState';
import { Button, Caption1, Field, Input, makeStyles, MessageBar, MessageBarActions, MessageBarBody, Spinner, Text, Textarea, tokens } from '@/ui/primitives';
import { WideDialog } from '@/ui/Dialogs';
import { ErrorState } from '@/ui/States';
import type { FieldSchema } from './SchemaForm';
import { useDesignService } from './services';
import { useCanvas } from './store';
import { useRunStream } from '@/lib/useRunStream';
import { VariablePicker } from './VariablePicker';

const useStyles = makeStyles({
  grid: { display: 'grid', gridTemplateColumns: 'minmax(0, 3fr) minmax(0, 2fr)', gap: tokens.spacingHorizontalXL, minHeight: '60vh' },
  column: { display: 'grid', alignContent: 'start', gap: tokens.spacingVerticalM, minWidth: 0 },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end' },
  grow: { flexGrow: 1 },
  answer: { whiteSpace: 'pre-wrap', padding: tokens.spacingHorizontalM, backgroundColor: tokens.colorNeutralBackground3, borderRadius: tokens.borderRadiusMedium, minHeight: '4em' },
  suggestion: { whiteSpace: 'pre-wrap' },
});

/** The schema's fields that the wide editor serves: the first template field, and the field that names a model. */
export function wideFields(schema: FieldSchema | undefined): { text?: string; model?: string } {
  const properties = (schema?.properties ?? {}) as Record<string, Record<string, unknown>>;
  const entries = Object.entries(properties);
  const text = entries.find(([, p]) => p['x-accepts'] === 'template')?.[0];
  const model = entries.find(([, p]) => typeof p['x-accepts'] === 'string' && (p['x-accepts'] as string).startsWith('model:'))?.[0];
  return { ...(text ? { text } : {}), ...(model ? { model } : {}) };
}

export function InstructionsEditor({ id, field, modelField, label }: { id: string; field: string; modelField?: string | undefined; label: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const context = useDesignService();
  const [open, setOpen] = useState(false);
  const [goal, setGoal] = useState('');
  const [message, setMessage] = useState('');
  const config = useCanvas((s) => s.nodes.find((n) => n.id === id)?.data.node.config);
  const readOnly = useCanvas((s) => s.readOnly);
  const updateConfig = useCanvas((s) => s.updateConfig);
  const [drafting, setDrafting] = useState<{ busy: boolean; suggestion?: string; error?: unknown }>({ busy: false });
  const trying = useRunStream(context?.service?.resume);
  const text = typeof config?.[field] === 'string' ? (config[field] as string) : '';
  const model = modelField && typeof config?.[modelField] === 'string' ? (config[modelField] as string) : undefined;
  const set = (value: string) => updateConfig(id, { ...(config ?? {}), [field]: value }, field);

  const draft = async () => {
    if (!context || !model) return;
    setDrafting({ busy: true });
    try {
      setDrafting({ busy: false, suggestion: await context.service.draft({ goal: goal.trim(), text, model }) });
    } catch (error) {
      setDrafting({ busy: false, error });
    }
  };
  const suggestion = drafting.suggestion;
  const send = async () => {
    if (!context || message.trim() === '') return;
    const draftHash = await context.prepare();
    trying.start(context.service.run({ draftHash, input: { text: message.trim() } }));
  };

  return (
    <>
      <Button size="small" appearance="subtle" icon={<ArrowMaximizeRegular />} onClick={() => setOpen(true)}>{t('instructions.open')}</Button>
      <WideDialog open={open} title={t('instructions.title', { name: label })} onClose={() => { setDrafting({ busy: false }); setOpen(false); }}>
        <div className={styles.grid}>
          <section className={styles.column} aria-label={t('instructions.editor')}>
            <div className={styles.row}>
              <Field label={label} className={styles.grow}>
                <Textarea value={text} rows={16} resize="vertical" disabled={readOnly !== false} onChange={(_, d) => set(d.value)} />
              </Field>
            </div>
            <VariablePicker nodeId={id} label={t('canvas.picker.insertInto', { field: label })}
              onPick={(reference) => set(`${text}${text && !text.endsWith(' ') ? ' ' : ''}${reference}`)} />
            {context && (
              <>
                <div className={styles.row}>
                  <Field label={t('instructions.goal')} {...(model ? {} : { hint: t('instructions.needsModel') })} className={styles.grow}>
                    <Input value={goal} onChange={(_, d) => setGoal(d.value)} disabled={readOnly !== false} />
                  </Field>
                  <Button icon={<SparkleRegular />} disabled={!model || goal.trim() === '' || readOnly !== false || drafting.busy} onClick={() => void draft()}>
                    {t('instructions.draft')}
                  </Button>
                </div>
                {drafting.busy && <Spinner size="tiny" label={t('instructions.drafting')} />}
                {suggestion !== undefined && (
                  <MessageBar intent="info" layout="multiline">
                    <MessageBarBody>
                      <Text weight="semibold">{t('instructions.suggestion')}</Text>
                      <div className={styles.suggestion}>{suggestion}</div>
                    </MessageBarBody>
                    <MessageBarActions>
                      <Button onClick={() => { set(suggestion); setDrafting({ busy: false }); }}>{t('instructions.accept')}</Button>
                      <Button onClick={() => setDrafting({ busy: false })}>{t('instructions.discard')}</Button>
                    </MessageBarActions>
                  </MessageBar>
                )}
                {drafting.error !== undefined && <ErrorState error={drafting.error} compact />}
              </>
            )}
          </section>
          {context && (
            <section className={styles.column} aria-label={t('instructions.try')}>
              <Text weight="semibold">{t('instructions.try')}</Text>
              <Caption1>{t('instructions.tryHint')}</Caption1>
              <div className={styles.row}>
                <Field label={t('test.message')} className={styles.grow}>
                  <Input value={message} onChange={(_, d) => setMessage(d.value)} onKeyDown={(e) => { if (e.key === 'Enter') void send(); }} />
                </Field>
                <Button icon={<SendRegular />} disabled={message.trim() === '' || isActive(trying.state)} onClick={() => void send()}>{t('test.send')}</Button>
              </div>
              {trying.state.status !== 'idle' && <div className={styles.answer} aria-live="polite">{trying.state.content || t(`test.status.${trying.state.status}`)}</div>}
            </section>
          )}
        </div>
      </WideDialog>
    </>
  );
}
