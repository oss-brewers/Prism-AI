// Retention (design 12, section 6.12): how long the workspace keeps its runs, sessions and transcripts, in days; empty keeps them until
// they are deleted.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import type { Retention } from '@/api/pending';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { Button, Card, Field, Input, makeStyles, Subtitle2, tokens } from '@/ui/primitives';
import { ErrorState, SkeletonBlock } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({ card: { display: 'grid', gap: tokens.spacingVerticalM, maxWidth: '480px' } });
/** The served retention's days as numbers: the description lets a number arrive as a string. */
function days(served: Partial<Record<keyof Retention, number | string | null>>): Retention {
  const at = (f: keyof Retention) => (served[f] === null || served[f] === undefined ? null : Number(served[f]));
  return { runsDays: at('runsDays'), sessionsDays: at('sessionsDays'), transcriptsDays: at('transcriptsDays') };
}

const fields = ['runsDays', 'sessionsDays', 'transcriptsDays'] as const;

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
  const invalid = fields.some((f) => value[f] !== null && (!Number.isInteger(value[f]) || value[f]! < 1));
  return (
    <form onSubmit={(e) => { e.preventDefault(); if (!invalid) save.mutate(value); }}>
      <Card className={styles.card}>
        <Subtitle2 as="h2">{t('settings.retention')}</Subtitle2>
        {fields.map((f) => (
          <Field key={f} label={t(`settings.retentionPage.${f}`)} hint={t('settings.retentionPage.hint')}
            {...(value[f] !== null && (!Number.isInteger(value[f]) || value[f]! < 1) ? { validationState: 'error' as const, validationMessage: t('settings.retentionPage.invalid') } : {})}>
            <Input type="number" min={1} disabled={!canChange} value={value[f] === null ? '' : String(value[f])}
              onChange={(_, d) => setDraft({ ...value, [f]: d.value === '' ? null : Number(d.value) })} />
          </Field>
        ))}
        {save.error && <ErrorState error={save.error} compact />}
        {canChange && <span><Button type="submit" appearance="primary" disabled={!draft || invalid || save.isPending}>{t('settings.retentionPage.save')}</Button></span>}
      </Card>
    </form>
  );
}
