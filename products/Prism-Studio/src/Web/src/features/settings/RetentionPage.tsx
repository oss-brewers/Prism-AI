// Retention (design 12, section 6.12; T11.6): how long the workspace keeps what it leaves behind, in days: its runs, sessions and transcripts,
// its uploaded files, the saved revisions of drafts, the record of webhook calls and the published versions nothing uses. Empty keeps a kind
// until it is deleted. A save states every setting: Studio replaces them all, so the page reads and sends all of them, and a setting beyond
// what the deployment allows is refused on its field.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { fieldProblems } from '@/forms/serverErrors';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { Button, Card, Field, Input, makeStyles, Subtitle2, tokens } from '@/ui/primitives';
import { ErrorState, SkeletonBlock } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({ card: { display: 'grid', gap: tokens.spacingVerticalM, maxWidth: '480px' } });

/** Every setting the server keeps, in the order the page shows them. */
const fields = ['runsDays', 'sessionsDays', 'transcriptsDays', 'uploadsDays', 'draftHistoryDays', 'webhookCallsDays', 'versionsDays'] as const;
type Setting = (typeof fields)[number];
type Retention = Record<Setting, number | null>;

/** The served retention's days as numbers: the description lets a number arrive as a string. */
function days(served: Partial<Record<Setting, number | string | null>>): Retention {
  const at = (f: Setting) => (served[f] === null || served[f] === undefined ? null : Number(served[f]));
  return Object.fromEntries(fields.map((f) => [f, at(f)])) as Retention;
}

export default function RetentionPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canChange = atLeast(workspace.role, 'admin');
  const retention = useQuery({ queryKey: key(ws, 'policy', 'retention'), queryFn: async ({ signal }) => days((await api.GET('/api/v1/workspaces/{workspace}/retention', { signal, params: { path: { workspace: ws } } })).data!) });
  const [draft, setDraft] = useState<Retention | null>(null);
  const save = useMutation({
    mutationFn: async (value: Retention) => days((await api.PUT('/api/v1/workspaces/{workspace}/retention', { params: { path: { workspace: ws } }, body: value })).data!),
    onSuccess: (saved) => { client.setQueryData(key(ws, 'policy', 'retention'), saved); setDraft(null); notify.success(t('settings.retentionPage.saved')); },
  });
  if (retention.error) return <ErrorState error={retention.error} onRetry={() => void retention.refetch()} />;
  if (!retention.data) return <SkeletonBlock lines={3} label={t('app.loading')} />;
  const value = draft ?? retention.data;
  const wrong = (f: Setting) => value[f] !== null && (!Number.isInteger(value[f]) || value[f]! < 1);
  const invalid = fields.some(wrong);
  // What Studio refused on a field (a number beyond the deployment's bound), until the field changes.
  const refused = Object.fromEntries(fieldProblems(save.error).filter((p) => (fields as readonly string[]).includes(p.field)).map((p) => [p.field, p.message])) as Partial<Record<Setting, string>>;
  return (
    <form onSubmit={(e) => { e.preventDefault(); if (!invalid) save.mutate(value); }}>
      <Card className={styles.card}>
        <Subtitle2 as="h2">{t('settings.retention')}</Subtitle2>
        {fields.map((f) => {
          const message = wrong(f) ? t('settings.retentionPage.invalid') : refused[f];
          return (
            <Field key={f} label={t(`settings.retentionPage.${f}`)} hint={t('settings.retentionPage.hint')}
              {...(message !== undefined ? { validationState: 'error' as const, validationMessage: message } : {})}>
              <Input type="number" min={1} disabled={!canChange} value={value[f] === null ? '' : String(value[f])}
                onChange={(_, d) => { if (save.error) save.reset(); setDraft({ ...value, [f]: d.value === '' ? null : Number(d.value) }); }} />
            </Field>
          );
        })}
        {save.error && Object.keys(refused).length === 0 && <ErrorState error={save.error} compact />}
        {canChange && <span><Button type="submit" appearance="primary" disabled={!draft || invalid || save.isPending}>{t('settings.retentionPage.save')}</Button></span>}
      </Card>
    </form>
  );
}
