// Publishing (design 12, section 6.4; design 04): the checklist's verdict, enabled only with no error (STU-CNV-4); the policy's findings
// with their rules, from the server's validation of the saved draft; a note for the version; and "Set live in" with the apps that use the
// design. The apps chosen travel with the publication (`setLive`): the version and every app's switch are one transaction, so either all of
// them are live on the version or nothing was published, and a refusal that concerns an app says which and why. An app whose live version
// evaluation sets gate is not offered: the version is made by this call, so no run of its sets has passed it yet. The outcome names the
// version and the apps it went live in; where a second person approves publications, the apps are set live when it is approved.
import { useEffect, useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { Finding, Publication } from '@/api/pending';
import { isApiError } from '@/api/problems';
import { announce } from '@/lib/announce';
import { Caption1, Checkbox, Field, makeStyles, MessageBar, MessageBarBody, MessageBarTitle, Spinner, Text, Textarea, tokens } from '@/ui/primitives';
import { FormDialog } from '@/ui/Dialogs';
import { messageOf } from './Checklist';
import type { DesignApp, DesignService } from './services';
import { useCanvas } from './store';

const useStyles = makeStyles({
  list: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL, display: 'grid', gap: tokens.spacingVerticalXXS },
  apps: { display: 'grid', gap: tokens.spacingVerticalXXS },
  why: { paddingInlineStart: tokens.spacingHorizontalXXL, color: tokens.colorNeutralForeground3 },
});

/** The policy's findings: those the server's passes 5 and 6 give (design 03, section 9), which the client cannot check. */
const isPolicy = (f: Finding) => /^(POL|STU-POL|CNV-5|CNV-6)/.test(f.code) || f.arguments?.rule !== undefined;

/** A refusal that concerns an app named to set live. Nothing was published: the version and the apps' switches are one transaction. */
export type LiveRefusal =
  | { kind: 'forbidden' | 'gone'; app: string }
  | { kind: 'gate'; app: string; set: string; result: string }
  | { kind: 'field'; message: string };

/** The refusal of a publication that is about its apps (L09, section 2.3), or null for any other failure, which shows as every failure does. */
export function liveRefusalOf(error: unknown): LiveRefusal | null {
  if (!isApiError(error)) return null;
  const details = { ...(error.problem.extensions ?? {}), ...(error.problem.details ?? {}) } as Record<string, unknown>;
  const app = typeof details.app === 'string' ? details.app : '';
  if (error.code === 'studio.app.gate_failed') return { kind: 'gate', app, set: String(details.set ?? ''), result: String(details.result ?? '') };
  // Forbidden for an app it names (the permission to set a live version), not for the design, whose refusal names no app.
  if (error.code === 'studio.auth.forbidden' && app !== '') return { kind: 'forbidden', app };
  if (error.status === 404 && app !== '') return { kind: 'gone', app };
  const field = error.problem.errors?.find((e) => e.field === 'setLive');
  return field ? { kind: 'field', message: field.message } : null;
}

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
  const whyId = useId();
  const findings = useCanvas((s) => s.findings);
  const errors = findings.filter((f) => f.severity === 'error');
  const [policy, setPolicy] = useState<Finding[] | null>(null);
  const [apps, setApps] = useState<DesignApp[]>([]);
  const [chosen, setChosen] = useState<Set<string>>(new Set());
  const [notes, setNotes] = useState('');
  const [outcome, setOutcome] = useState<{ publication: Publication; liveIn: string[] } | null>(null);
  // A publication that waits for a second person, with the apps that are set live when it is approved.
  const [waiting, setWaiting] = useState<{ liveIn: string[] } | null>(null);
  const [refusal, setRefusal] = useState<LiveRefusal | null>(null);

  useEffect(() => {
    if (!open) return undefined;
    // The editor mounts the dialog afresh each time it opens, so its state starts empty.
    let live = true;
    void (async () => {
      const [validation, used] = await Promise.all([
        prepare().then((hash) => service.validate(hash)).catch(() => null),
        service.apps().catch(() => [] as DesignApp[]),
      ]);
      if (!live) return;
      setPolicy((validation?.findings ?? []).filter((f) => f.severity !== 'info' && isPolicy(f)));
      setApps(used);
    })();
    return () => { live = false; };
  }, [open, prepare, service]);

  const policyErrors = (policy ?? []).filter((f) => f.severity === 'error');
  const blocked = errors.length > 0 || policyErrors.length > 0;
  const nameOf = (slug: string) => apps.find((a) => a.slug === slug || a.id === slug)?.name ?? slug;

  return (
    <FormDialog open={open} title={outcome ? t('publish.doneTitle') : waiting ? t('publish.waitingTitle') : t('publish.title')}
      submitLabel={outcome || waiting ? t('common.done') : t('publish.publish')}
      submitDisabled={!outcome && !waiting && (blocked || policy === null)} onClose={onClose}
      onSubmit={async () => {
        if (outcome || waiting) return true;
        setRefusal(null);
        const draftHash = await prepare();
        // Only what is offered is sent: an app that became gated or went away while the dialog was open is not named.
        const setLive = apps.filter((a) => !a.gated && chosen.has(a.slug)).map((a) => a.slug);
        let result: Awaited<ReturnType<DesignService['publish']>>;
        try {
          result = await service.publish({ draftHash, ...(notes.trim() ? { notes: notes.trim() } : {}), ...(setLive.length > 0 ? { setLive } : {}) });
        } catch (error) {
          const refused = liveRefusalOf(error);
          if (!refused) throw error;
          // Nothing was published. The apps are read again: one that is gone, or gated since, is no longer offered.
          setRefusal(refused);
          const used = await service.apps().catch(() => null);
          if (used) {
            setApps(used);
            setChosen((c) => new Set(used.filter((a) => !a.gated && c.has(a.slug)).map((a) => a.slug)));
          }
          announce(t('publish.refused.title'));
          return false;
        }
        if ('pending' in result) {
          // The workspace asks a second person: the publication waits in the inbox, and its apps travel with it.
          setWaiting({ liveIn: setLive.map(nameOf) });
          announce(t('publish.waiting'));
          return false;
        }
        const publication = result;
        const liveIn = (publication.live ?? []).map((l) => nameOf(l.app));
        setOutcome({ publication, liveIn });
        onPublished?.(publication, liveIn);
        announce(t('publish.published', { number: publication.version.number }));
        return false;
      }}>
      {waiting ? (
        <>
          <Text>{t('publish.waiting')}</Text>
          {waiting.liveIn.length > 0 && <Text>{t('publish.waitingLive', { apps: waiting.liveIn.join(', '), count: waiting.liveIn.length })}</Text>}
        </>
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
              <Caption1>{t('publish.setLiveHint')}</Caption1>
              {apps.map((a) => (a.gated ? (
                // Not offered: the version this publication makes has no evaluation run, so the app's gates would refuse it, and with it the publication.
                <div key={a.slug}>
                  <Checkbox checked={false} disabled label={t('publish.appLive', { name: a.name, version: a.liveVersion ?? '—' })} aria-describedby={`${whyId}-${a.slug}`} />
                  <Caption1 block id={`${whyId}-${a.slug}`} className={styles.why}>{t('publish.gated')}</Caption1>
                </div>
              ) : (
                <Checkbox key={a.slug} checked={chosen.has(a.slug)}
                  label={t('publish.appLive', { name: a.name, version: a.liveVersion ?? '—' })}
                  onChange={(_, d) => { setRefusal(null); setChosen((s) => { const n = new Set(s); if (d.checked === true) n.add(a.slug); else n.delete(a.slug); return n; }); }} />
              )))}
            </fieldset>
          )}
          {refusal && (
            <MessageBar intent="error" layout="multiline">
              <MessageBarBody>
                <MessageBarTitle>{t('publish.refused.title')}</MessageBarTitle>
                {refusal.kind === 'field' ? refusal.message
                  : refusal.kind === 'gate' ? t('publish.refused.gate', { app: nameOf(refusal.app), set: refusal.set, result: refusal.result })
                    : t(`publish.refused.${refusal.kind}`, { app: nameOf(refusal.app) })}
              </MessageBarBody>
            </MessageBar>
          )}
        </>
      )}
    </FormDialog>
  );
}
