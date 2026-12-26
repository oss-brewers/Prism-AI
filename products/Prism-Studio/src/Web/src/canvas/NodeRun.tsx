// A node in the panel after a test (design 12, section 6.4): what it was given, what it gave, its time and cost. A flow's node may also be
// run alone with an input of its own (single-node runs), against the saved draft.
import { PlayRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { formatCurrency, formatDuration } from '@/lib/format';
import type { NodeRunState } from '@/lib/runState';
import { Button, Caption1, Field, makeStyles, MessageBar, MessageBarBody, Text, Textarea, tokens } from '@/ui/primitives';
import { useDesignService } from './services';
import { useCanvas } from './store';
import { useRunStream } from '@/lib/useRunStream';

const useStyles = makeStyles({
  root: { display: 'grid', gap: tokens.spacingVerticalS, borderTop: `1px solid ${tokens.colorNeutralStroke2}`, paddingBlockStart: tokens.spacingVerticalM },
  pre: { margin: 0, padding: tokens.spacingHorizontalS, backgroundColor: tokens.colorNeutralBackground3, borderRadius: tokens.borderRadiusMedium, fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200, whiteSpace: 'pre-wrap', overflowWrap: 'anywhere', maxHeight: '200px', overflowY: 'auto' },
});

const shown = (value: unknown) => (typeof value === 'string' ? value : JSON.stringify(value, null, 2));

function RunRecord({ run }: { run: NodeRunState }) {
  const { t } = useTranslation();
  const styles = useStyles();
  return (
    <>
      <Text>
        {t(`canvas.overlay.${run.status}`)}
        {run.durationMs !== undefined && ` · ${formatDuration(run.durationMs)}`}
        {run.usage?.cost !== undefined && ` · ${formatCurrency(run.usage.cost, run.usage.currency ?? 'GBP')}`}
        {run.port && run.port !== 'default' && ` · ${t('nodeRun.port', { port: run.port })}`}
      </Text>
      {run.error && <MessageBar intent={run.error.handled ? 'warning' : 'error'}><MessageBarBody>{run.error.message || run.error.code}</MessageBarBody></MessageBar>}
      {run.input !== undefined && <><Caption1>{t('nodeRun.input')}</Caption1><pre className={styles.pre}>{shown(run.input)}</pre></>}
      {run.output !== undefined && <><Caption1>{t('nodeRun.output')}</Caption1><pre className={styles.pre}>{shown(run.output)}</pre></>}
    </>
  );
}

export function NodeRun({ id }: { id: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const context = useDesignService();
  const kind = useCanvas((s) => s.base.kind);
  const last = useCanvas((s) => s.overlay[id]);
  const single = useRunStream(context?.service?.resume);
  const [input, setInput] = useState('{}');
  const [invalid, setInvalid] = useState(false);
  const alone = single.state.nodes[id];
  if (!last && (kind !== 'flow' || !context)) return null;

  const runAlone = async () => {
    if (!context) return;
    let parsed: unknown;
    try { parsed = JSON.parse(input); } catch { setInvalid(true); return; }
    if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) { setInvalid(true); return; }
    setInvalid(false);
    const draftHash = await context.prepare();
    single.start(context.service.runNode(id, { draftHash, input: parsed as Record<string, unknown> }));
  };

  return (
    <section className={styles.root} aria-label={t('nodeRun.title')}>
      {last && <><Text weight="semibold">{t('nodeRun.lastTest')}</Text><RunRecord run={last} /></>}
      {kind === 'flow' && context && (
        <>
          <Text weight="semibold">{t('nodeRun.alone')}</Text>
          <Field label={t('nodeRun.inputLabel')} {...(invalid ? { validationState: 'error' as const, validationMessage: t('nodeRun.invalid') } : {})}>
            <Textarea value={input} onChange={(_, d) => setInput(d.value)} resize="vertical" style={{ fontFamily: 'monospace' }} />
          </Field>
          <span><Button icon={<PlayRegular />} disabled={single.state.status === 'running'} onClick={() => void runAlone()}>{t('nodeRun.run')}</Button></span>
          {alone && <RunRecord run={alone} />}
          {single.state.error && <MessageBar intent="error"><MessageBarBody>{single.state.error.message || t('test.failed')}</MessageBarBody></MessageBar>}
        </>
      )}
    </section>
  );
}
