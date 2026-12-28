// What a context layer adds to its canvas (design 12, section 6.4; L10, section 6.5): the sample pane, where a document is dropped or chosen
// and pinned, and each stage's result is stepped through with its node selected on the canvas; the try pane over the layer's datasets; and
// activation, which shows what a version would change against the one in force before it is made current.
import { ChevronLeftRegular, ChevronRightRegular } from '@fluentui/react-icons';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { DraftSample, Version } from '@/api/pending';
import { Button, Caption1, Field, makeStyles, MessageBar, MessageBarBody, ProgressBar, Select, Spinner, Text, tokens } from '@/ui/primitives';
import { FormDialog } from '@/ui/Dialogs';
import { DropZone } from '@/ui/DropZone';
import { ErrorState } from '@/ui/States';
import type { CanvasDocument } from './document';
import type { Activation, DesignService } from './services';
import { useCanvasStore } from './store';
import { diffDocuments } from './versionDiff';

const useStyles = makeStyles({
  root: { display: 'grid', gap: tokens.spacingVerticalS, padding: tokens.spacingHorizontalM },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  list: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL },
});

export function SamplePane({ service }: { service: DesignService }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const store = useCanvasStore();
  const [sample, setSample] = useState<DraftSample | null>(null);
  const [pinned, setPinned] = useState<File | null>(null);
  const [step, setStep] = useState(0);
  const [progress, setProgress] = useState<number | null>(null);
  const [error, setError] = useState<unknown>(null);
  const run = async (file: File) => {
    setPinned(file);
    setError(null);
    setProgress(0);
    try {
      const result = await service.sample(file, setProgress);
      setSample(result);
      setStep(0);
    } catch (e) {
      setError(e);
    } finally {
      setProgress(null);
    }
  };
  const stage = sample?.stages[step];
  // The stage's node is selected on the canvas, so that its result reads beside it.
  useEffect(() => {
    if (!stage) return;
    const s = store.getState();
    if (s.nodes.some((n) => n.id === stage.nodeId)) { s.select([stage.nodeId]); s.focus(stage.nodeId); }
  }, [stage, store]);
  return (
    <section className={styles.root} aria-label={t('contextCanvas.sample.title')}>
      <DropZone accept={['.pdf', '.docx', '.txt', '.md', '.html']} maxBytes={50 * 1024 * 1024} describe={(n) => t('contextCanvas.sample.drop', { count: n })}
        browseLabel={t('contextCanvas.sample.choose')} disabled={progress !== null} onFiles={(files) => { if (files[0]) void run(files[0]); }} />
      {progress !== null && <ProgressBar value={progress} max={1} aria-label={t('contextCanvas.sample.running')} />}
      {error !== null && <ErrorState error={error} compact />}
      {pinned && sample && (
        <>
          <div className={styles.row}>
            <Text weight="semibold">{t('contextCanvas.sample.pinned', { name: sample.document })}</Text>
            <Button size="small" onClick={() => void run(pinned)}>{t('contextCanvas.sample.again')}</Button>
          </div>
          <div className={styles.row} role="group" aria-label={t('contextCanvas.sample.stages')}>
            <Button size="small" icon={<ChevronLeftRegular />} disabled={step === 0} onClick={() => setStep((s) => s - 1)} aria-label={t('contextCanvas.sample.previous')} />
            <Text>{t('contextCanvas.sample.stageOf', { n: step + 1, count: sample.stages.length })}</Text>
            <Button size="small" icon={<ChevronRightRegular />} disabled={step >= sample.stages.length - 1} onClick={() => setStep((s) => s + 1)} aria-label={t('contextCanvas.sample.next')} />
          </div>
          {stage && (
            <div role="region" aria-label={t('contextCanvas.sample.result', { stage: stage.label })}>
              <Text weight="semibold" block>{stage.label}</Text>
              <Caption1 block>{stage.summary}</Caption1>
              <ul className={styles.list}>{stage.items.map((item, i) => <li key={i}><Text>{item}</Text></li>)}</ul>
            </div>
          )}
        </>
      )}
    </section>
  );
}

export function ActivateDialog({ service, activeVersion, onClose }: { service: DesignService; activeVersion: number | undefined; onClose: () => void }) {
  const { t } = useTranslation();
  const [versions, setVersions] = useState<Version[] | null>(null);
  const [picked, setPicked] = useState<number | undefined>(undefined);
  const [docs, setDocs] = useState<Record<number, CanvasDocument>>({});
  const [outcome, setOutcome] = useState<Activation | null>(null);
  useEffect(() => {
    let live = true;
    void service.versions().then((v) => { if (live) setVersions([...v].sort((a, b) => b.number - a.number)); });
    return () => { live = false; };
  }, [service]);
  const chosen = picked ?? versions?.find((v) => v.number !== activeVersion)?.number ?? versions?.[0]?.number;
  useEffect(() => {
    let live = true;
    for (const n of [chosen, activeVersion]) {
      if (n === undefined || docs[n]) continue;
      void service.version(n).then((v) => { if (live) setDocs((d) => ({ ...d, [n]: v.document })); });
    }
    return () => { live = false; };
  }, [chosen, activeVersion, service, docs]);
  const diff = chosen !== undefined && activeVersion !== undefined && docs[chosen] && docs[activeVersion] ? diffDocuments(docs[activeVersion]!, docs[chosen]!) : null;
  const nameOf = (n: { id: string; name?: string }) => n.name ?? n.id;
  return (
    <FormDialog open title={t('contextCanvas.activate.title')} submitLabel={outcome ? t('common.done') : t('contextCanvas.activate.submit')}
      submitDisabled={!outcome && (chosen === undefined || chosen === activeVersion)} onClose={onClose}
      onSubmit={async () => {
        if (outcome) return true;
        setOutcome(await service.activate(chosen!));
        return false;
      }}>
      {outcome ? <MessageBar intent="success"><MessageBarBody>{t('contextCanvas.activate.started', { version: chosen ?? 0 })}</MessageBarBody></MessageBar> : versions === null ? <Spinner size="tiny" /> : (
        <>
          <Text>{activeVersion !== undefined ? t('contextCanvas.activate.current', { version: activeVersion }) : t('contextCanvas.activate.noneCurrent')}</Text>
          <Field label={t('contextCanvas.activate.version')}>
            <Select value={chosen === undefined ? '' : String(chosen)} onChange={(_, d) => setPicked(Number(d.value))}>
              {versions.map((v) => <option key={v.number} value={v.number}>{t('versions.number', { number: v.number })}</option>)}
            </Select>
          </Field>
          {activeVersion !== undefined && chosen !== undefined && chosen !== activeVersion && (
            <section aria-label={t('contextCanvas.activate.preview')}>
              <Text weight="semibold">{t('contextCanvas.activate.preview')}</Text>
              {!diff ? <Spinner size="tiny" /> : diff.same ? <Text block>{t('versions.same')}</Text> : (
                <ul>
                  {diff.added.map((n) => <li key={`a${n.id}`}><Text>{t('apps.setLive.added', { name: nameOf(n) })}</Text></li>)}
                  {diff.removed.map((n) => <li key={`r${n.id}`}><Text>{t('apps.setLive.removed', { name: nameOf(n) })}</Text></li>)}
                  {diff.changed.map((c) => <li key={`c${c.id}`}><Text>{t('versions.changedFields', { name: nameOf(c.after), fields: c.fields.join(', ') })}</Text></li>)}
                </ul>
              )}
              <Caption1 block>{t('contextCanvas.activate.reprocess')}</Caption1>
            </section>
          )}
        </>
      )}
    </FormDialog>
  );
}
