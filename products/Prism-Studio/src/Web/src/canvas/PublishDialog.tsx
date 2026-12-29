// Publishing (design 12, section 6.4; design 04): the checklist's verdict, enabled only with no error (STU-CNV-4); the policy's findings
// with their rules, from the server's validation of the saved draft; a note for the version; and "Set live in" with the apps that use the
// design. The outcome names the version and the apps it went live in.
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { App, Finding, Publication } from '@/api/pending';
import { announce } from '@/lib/announce';
import { Caption1, Checkbox, Field, makeStyles, MessageBar, MessageBarBody, MessageBarTitle, Spinner, Text, Textarea, tokens } from '@/ui/primitives';
import { FormDialog } from '@/ui/Dialogs';
import { messageOf } from './Checklist';
import type { DesignService } from './services';
import { useCanvas } from './store';

const useStyles = makeStyles({
  list: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL, display: 'grid', gap: tokens.spacingVerticalXXS },
  apps: { display: 'grid', gap: tokens.spacingVerticalXXS },
});

/** The policy's findings: those the server's passes 5 and 6 give (design 03, section 9), which the client cannot check. */
const isPolicy = (f: Finding) => /^(POL|STU-POL|CNV-5|CNV-6)/.test(f.code) || f.arguments?.rule !== undefined;

export interface PublishDialogProps {
  open: boolean;
  service: DesignService;
  prepare: () => Promise<string>;
  onClose: () => void;
  onPublished?: (publication: Publication, liveIn: string[]) => void;
}

export function PublishDialog({ open, service, prepare, onClose, onPublished }: PublishDialogProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const findings = useCanvas((s) => s.findings);
  const errors = findings.filter((f) => f.severity === 'error');
  const [policy, setPolicy] = useState<Finding[] | null>(null);
  const [apps, setApps] = useState<App[]>([]);
  const [chosen, setChosen] = useState<Set<string>>(new Set());
  const [notes, setNotes] = useState('');
  const [outcome, setOutcome] = useState<{ publication: Publication; liveIn: string[] } | null>(null);
  const [waiting, setWaiting] = useState(false);

  useEffect(() => {
    if (!open) return undefined;
    // The editor mounts the dialog afresh each time it opens, so its state starts empty.
    let live = true;
    void (async () => {
      const [validation, used] = await Promise.all([
        prepare().then((hash) => service.validate(hash)).catch(() => null),
        service.apps().catch(() => [] as App[]),
      ]);
      if (!live) return;
      setPolicy((validation?.findings ?? []).filter((f) => f.severity !== 'info' && isPolicy(f)));
      setApps(used);
    })();
    return () => { live = false; };
  }, [open, prepare, service]);

  const policyErrors = (policy ?? []).filter((f) => f.severity === 'error');
  const blocked = errors.length > 0 || policyErrors.length > 0;

  return (
    <FormDialog open={open} title={outcome ? t('publish.doneTitle') : waiting ? t('publish.waitingTitle') : t('publish.title')}
      submitLabel={outcome || waiting ? t('common.done') : t('publish.publish')}
      submitDisabled={!outcome && !waiting && (blocked || policy === null)} onClose={onClose}
      onSubmit={async () => {
        if (outcome || waiting) return true;
        const draftHash = await prepare();
        const result = await service.publish({ draftHash, ...(notes.trim() ? { notes: notes.trim() } : {}) });
        if ('pending' in result) {
          // The workspace asks a second person: the publication waits in the inbox.
          setWaiting(true);
          announce(t('publish.waiting'));
          return false;
        }
        const publication = result;
        const liveIn: string[] = [];
        for (const app of apps.filter((a) => chosen.has(a.slug))) {
          await service.setLive(app.slug, publication.version.number);
          liveIn.push(app.name);
        }
        setOutcome({ publication, liveIn });
        onPublished?.(publication, liveIn);
        announce(t('publish.published', { number: publication.version.number }));
        return false;
      }}>
      {waiting ? (
        <Text>{t('publish.waiting')}</Text>
      ) : outcome ? (
        <>
          <Text>{outcome.publication.unchanged ? t('publish.unchanged', { number: outcome.publication.version.number }) : t('publish.published', { number: outcome.publication.version.number })}</Text>
          {outcome.liveIn.length > 0 && <Text>{t('publish.liveIn', { apps: outcome.liveIn.join(', ') })}</Text>}
          {outcome.publication.warnings.length > 0 && (
            <ul className={styles.list} aria-label={t('publish.warnings')}>
              {outcome.publication.warnings.map((w, i) => <li key={`${w.code}-${i}`}>{messageOf(t as never, w)}</li>)}
            </ul>
          )}
        </>
      ) : (
        <>
          {errors.length > 0 ? (
            <MessageBar intent="error" layout="multiline">
              <MessageBarBody><MessageBarTitle>{t('publish.blocked')}</MessageBarTitle>{t('publish.fixFirst', { count: errors.length })}</MessageBarBody>
            </MessageBar>
          ) : (
            <MessageBar intent="success"><MessageBarBody>{t('publish.ready')}</MessageBarBody></MessageBar>
          )}
          {policy === null ? <Spinner size="tiny" label={t('publish.checkingPolicy')} /> : policy.length > 0 && (
            <section aria-label={t('publish.policy')}>
              <Text weight="semibold">{t('publish.policy')}</Text>
              <ul className={styles.list}>
                {policy.map((f, i) => (
                  <li key={`${f.code}-${i}`}>
                    {messageOf(t as never, f)}
                    {f.arguments?.rule !== undefined && <Caption1 block>{t('publish.rule', { rule: f.arguments.rule })}</Caption1>}
                  </li>
                ))}
              </ul>
            </section>
          )}
          <Field label={t('publish.notes')} hint={t('publish.notesHint')}>
            <Textarea value={notes} onChange={(_, d) => setNotes(d.value)} />
          </Field>
          {apps.length > 0 && (
            <fieldset className={styles.apps} style={{ border: 0, padding: 0, margin: 0 }}>
              <legend><Text weight="semibold">{t('publish.setLiveIn')}</Text></legend>
              {apps.map((a) => (
                <Checkbox key={a.slug} checked={chosen.has(a.slug)}
                  label={t('publish.appLive', { name: a.name, version: a.liveVersion ?? '—' })}
                  onChange={(_, d) => setChosen((s) => { const n = new Set(s); if (d.checked === true) n.add(a.slug); else n.delete(a.slug); return n; })} />
              ))}
            </fieldset>
          )}
        </>
      )}
    </FormDialog>
  );
}
