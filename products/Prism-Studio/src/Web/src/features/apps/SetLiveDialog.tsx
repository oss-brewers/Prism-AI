// Set live (design 12, section 6.5; L09, section 3.5): a version of the app's design, its difference by step from the live version, a
// reason, and the history of what was live when, from which an earlier version is chosen to roll back. A refusal by an evaluation gate
// names the gate and its result; a workspace that wants a second approver sends the change to the inbox.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { asLiveChange } from '@/api/apps';
import { api } from '@/api/client';
import { areaKey, key } from '@/api/keys';
import { isApiError } from '@/api/problems';
import type { App } from '@/api/pending';
import type { CanvasDocument } from '@/canvas/document';
import { diffDocuments } from '@/canvas/versionDiff';
import { formatRelative } from '@/lib/format';
import { useRequiredWorkspace } from '@/lib/session';
import { asVersion } from '@/api/designs';
import { FormDialog } from '@/ui/Dialogs';
import { Button, Caption1, Field, makeStyles, MessageBar, MessageBarBody, MessageBarTitle, Select, Spinner, Text, Textarea, tokens } from '@/ui/primitives';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXXS, maxHeight: '180px', overflowY: 'auto' },
  item: { display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: tokens.spacingHorizontalS },
  diff: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL },
});

type VersionDoc = { number: number; document: CanvasDocument };

function useVersionDocument(ws: string, app: App, number: number | undefined) {
  return useQuery({
    queryKey: key(ws, 'versions', app.design.solution, app.design.slug, number ?? 0),
    enabled: number !== undefined,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number}', {
      signal, params: { path: { workspace: ws, solution: app.design.solution, design: app.design.slug, number: number! } },
    })).data! as unknown as VersionDoc,
    staleTime: Infinity,
  });
}

export function SetLiveDialog({ app, onClose }: { app: App; onClose: () => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const ws = useRequiredWorkspace().slug;
  const path = { workspace: ws, solution: app.design.solution, design: app.design.slug };
  const versions = useQuery({
    queryKey: key(ws, 'versions', app.design.solution, app.design.slug, 'list'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions', { signal, params: { path, query: { limit: 100 } } })).data!,
  });
  const history = useQuery({
    queryKey: key(ws, 'apps', 'history', app.slug),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/apps/{app}/live/history', { signal, params: { path: { workspace: ws, app: app.slug } } })).data!.items.map(asLiveChange),
  });
  const numbers = useMemo(() => [...(versions.data?.items ?? [])].map(asVersion).sort((a, b) => b.number - a.number), [versions.data]);
  const [picked, setChosen] = useState<number | undefined>(undefined);
  const [reason, setReason] = useState('');
  const [gate, setGate] = useState<{ set: string; result: string } | null>(null);
  const [pending, setPending] = useState(false);
  // The newest version other than the live one is offered first.
  const first = numbers.find((v) => v.number !== app.liveVersion)?.number ?? numbers[0]?.number;
  const chosen = picked ?? first;
  const live = useVersionDocument(ws, app, app.liveVersion);
  const next = useVersionDocument(ws, app, chosen);
  const diff = live.data && next.data ? diffDocuments(live.data.document, next.data.document) : null;
  const nameOf = (n: { id: string; name?: string }) => n.name ?? n.id;

  return (
    <FormDialog open title={t('apps.setLive.title', { name: app.name })} submitLabel={pending ? t('common.done') : t('apps.setLive.submit')}
      submitDisabled={chosen === undefined || (!pending && chosen === app.liveVersion)} onClose={onClose}
      onSubmit={async () => {
        if (pending || chosen === undefined) return true;
        setGate(null);
        try {
          const result = await api.PUT('/api/v1/workspaces/{workspace}/apps/{app}/live', {
            params: { path: { workspace: ws, app: app.slug } }, body: { version: chosen, ...(reason.trim() ? { reason: reason.trim() } : {}) },
          });
          void client.invalidateQueries({ queryKey: areaKey(ws, 'apps') });
          if (result.response.status === 202) { setPending(true); return false; }
          notify.success(t('apps.setLive.done', { version: chosen }));
          return true;
        } catch (error) {
          if (isApiError(error, 'studio.app.gate_failed')) {
            const d = { ...(error.problem.extensions ?? {}), ...(error.problem.details ?? {}) } as Record<string, unknown>;
            setGate({ set: String(d.set ?? ''), result: String(d.result ?? '') });
            return false;
          }
          throw error;
        }
      }}>
      {pending ? <MessageBar intent="info"><MessageBarBody>{t('apps.setLive.pending')}</MessageBarBody></MessageBar> : (
        <>
          {versions.isPending ? <Spinner size="tiny" label={t('app.loading')} /> : numbers.length === 0 ? <Text>{t('apps.setLive.noVersions')}</Text> : (
            <Field label={t('apps.setLive.version')}>
              <Select value={chosen === undefined ? '' : String(chosen)} onChange={(_, d) => { setChosen(Number(d.value)); setGate(null); }}>
                {numbers.map((v) => (
                  <option key={v.number} value={v.number}>
                    {t('apps.setLive.option', { version: v.number, when: formatRelative(v.publishedAt) })}{v.number === app.liveVersion ? ` · ${t('apps.setLive.liveNow')}` : ''}
                  </option>
                ))}
              </Select>
            </Field>
          )}
          {chosen !== undefined && app.liveVersion !== undefined && chosen !== app.liveVersion && (
            <section aria-label={t('apps.setLive.difference')}>
              <Text weight="semibold">{t('apps.setLive.against', { version: chosen, live: app.liveVersion })}</Text>
              {!diff ? <Spinner size="tiny" label={t('app.loading')} /> : diff.same ? <Text block>{t('versions.same')}</Text> : (
                <ul className={styles.diff}>
                  {diff.added.map((n) => <li key={`a${n.id}`}>{t('apps.setLive.added', { name: nameOf(n) })}</li>)}
                  {diff.removed.map((n) => <li key={`r${n.id}`}>{t('apps.setLive.removed', { name: nameOf(n) })}</li>)}
                  {diff.changed.map((c) => <li key={`c${c.id}`}>{t('versions.changedFields', { name: nameOf(c.after), fields: c.fields.join(', ') })}</li>)}
                  {diff.settings && <li>{t('versions.settingsChanged')}</li>}
                </ul>
              )}
            </section>
          )}
          {gate && (
            <MessageBar intent="error" layout="multiline">
              <MessageBarBody>
                <MessageBarTitle>{t('problem.appGateFailed')}</MessageBarTitle>
                {t('apps.setLive.gate', { set: gate.set, result: gate.result })}
              </MessageBarBody>
            </MessageBar>
          )}
          <Field label={t('apps.setLive.reason')}>
            <Textarea value={reason} onChange={(_, d) => setReason(d.value)} />
          </Field>
          <section aria-label={t('apps.setLive.history')}>
            <Text weight="semibold">{t('apps.setLive.history')}</Text>
            {history.isPending ? <Spinner size="tiny" /> : (
              <ul className={styles.list}>
                {(history.data ?? []).map((h, i) => (
                  <li key={`${h.version}-${i}`} className={styles.item}>
                    <span>
                      <Text>{t('apps.setLive.historyItem', { version: h.version, name: h.by.name, when: formatRelative(h.at) })}</Text>
                      {h.reason && <Caption1 block>{h.reason}</Caption1>}
                    </span>
                    {h.version !== app.liveVersion && (
                      <Button size="small" onClick={() => { setChosen(h.version); setGate(null); }} aria-label={t('apps.setLive.rollBackTo', { version: h.version })}>
                        {t('apps.setLive.rollBack')}
                      </Button>
                    )}
                  </li>
                ))}
              </ul>
            )}
          </section>
        </>
      )}
    </FormDialog>
  );
}
