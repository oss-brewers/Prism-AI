// The apps area (design 12, section 6.5): a grid of the apps this person may use, with each app's kind, live version, access and state; New
// app for a builder; an app's own page with its tabs. An app's chat is a module of its own (features/chat).
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { AddRegular, AppsRegular, ChatRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, Route, Routes, useNavigate } from 'react-router';
import { api } from '@/api/client';
import { areaKey } from '@/api/keys';
import { useAllDesigns, useApps, useSolutions } from '@/api/hooks/solutions';
import type { App, DesignKind } from '@/api/pending';
import { formatRelative } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { DesignKindLabel } from '@/ui/DesignKind';
import { FormDialog } from '@/ui/Dialogs';
import { Page } from '@/ui/Page';
import { Button, Card, Field, Input, makeStyles, Select, Text, tokens } from '@/ui/primitives';
import { StatusBadge } from '@/ui/StatusBadge';
import { EmptyState, ErrorState, SkeletonRows, useDelayed } from '@/ui/States';
import { AppPage } from './AppPage';

// The kinds the dialog makes (the server's AppKind; a2a and agui are reserved). A flow is an app of one of these kinds (the server has no kind
// flow). An app of kind schedule, webhook or channel has its schedules, its webhook or its channels set up on its own page.
export const appKinds: readonly App['kind'][] = ['chat', 'api', 'schedule', 'webhook', 'channel', 'search'];

/** The kinds of design each kind of app serves (the server's AppKinds.Serves; design 06, section 1). */
export function serves(kind: App['kind'], design: DesignKind): boolean {
  switch (kind) {
    case 'chat': return design === 'agent' || design === 'team' || design === 'flow';
    case 'api': return true;
    case 'schedule': case 'webhook': case 'channel': return design === 'agent' || design === 'flow';
    case 'search': return design === 'context';
    default: return false;
  }
}

const useStyles = makeStyles({
  cards: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingHorizontalM, gridTemplateColumns: 'repeat(auto-fill, minmax(280px, 1fr))' },
  card: { display: 'grid', gap: tokens.spacingVerticalS, height: '100%', boxSizing: 'border-box' },
  head: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, justifyContent: 'space-between' },
  link: { color: tokens.colorNeutralForeground1, textDecorationLine: 'none', ':hover': { textDecorationLine: 'underline' } },
  muted: { color: tokens.colorNeutralForeground3 },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
});

function NewAppDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const client = useQueryClient();
  const ws = useRequiredWorkspace().slug;
  const solutions = useSolutions(ws);
  const { designs } = useAllDesigns(ws, solutions.data?.items);
  const [name, setName] = useState('');
  const [kind, setKind] = useState<App['kind']>('chat');
  const [design, setDesign] = useState('');
  const [nameError, setNameError] = useState<string | undefined>(undefined);
  const create = useMutation({
    mutationFn: async () => (await api.POST('/api/v1/workspaces/{workspace}/apps', { params: { path: { workspace: ws } }, body: { name: name.trim(), kind, design } })).data!,
    onSuccess: (app) => {
      void client.invalidateQueries({ queryKey: areaKey(ws, 'apps') });
      navigate(`/w/${ws}/apps/${app.slug}`);
    },
  });
  return (
    <FormDialog open={open} title={t('apps.new.title')} submitLabel={t('apps.new.create')} submitDisabled={design === ''} onClose={onClose}
      onSubmit={async () => {
        if (name.trim() === '') { setNameError(t('apps.new.nameRequired')); return false; }
        await create.mutateAsync();
        return true;
      }}>
      <Field label={t('apps.new.name')} required {...(nameError ? { validationMessage: nameError, validationState: 'error' as const } : {})}>
        <Input value={name} onChange={(_, d) => { setName(d.value); setNameError(undefined); }} />
      </Field>
      <Field label={t('apps.new.kind')} hint={t(`apps.new.kindHint.${kind}`)}>
        <Select value={kind} onChange={(_, d) => { const next = d.value as App['kind']; setKind(next); if (!designs.some((x) => x.slug === design && serves(next, x.kind))) setDesign(''); }}>
          {appKinds.map((k) => <option key={k} value={k}>{t(`apps.kind.${k}`)}</option>)}
        </Select>
      </Field>
      <Field label={t('apps.new.design')} hint={t('apps.new.designHint')}>
        <Select value={design} onChange={(_, d) => setDesign(d.value)}>
          <option value="">{t('apps.new.chooseDesign')}</option>
          {designs.filter((d) => serves(kind, d.kind)).map((d) => <option key={d.id} value={d.slug}>{d.name}</option>)}
        </Select>
      </Field>
    </FormDialog>
  );
}

function AppsGrid() {
  const { t } = useTranslation();
  const styles = useStyles();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const apps = useApps(ws);
  const [creating, setCreating] = useState(false);
  const skeleton = useDelayed(apps.isPending);
  const canBuild = atLeast(workspace.role, 'builder');
  const items = apps.data?.items ?? [];
  return (
    <Page title={t('area.apps.title')} primary={canBuild ? <Button appearance="primary" icon={<AddRegular />} onClick={() => setCreating(true)}>{t('apps.new.title')}</Button> : undefined}>
      {apps.error ? <ErrorState error={apps.error} onRetry={() => void apps.refetch()} />
        : apps.isPending ? (skeleton ? <SkeletonRows rows={4} label={t('app.loading')} /> : null)
          : items.length === 0 ? (
            <EmptyState icon={AppsRegular} title={t('area.apps.firstUse')} body={t('area.apps.intro')}
              action={canBuild ? <Button appearance="primary" onClick={() => setCreating(true)}>{t('apps.new.title')}</Button> : undefined} />
          ) : (
            <ul className={styles.cards} aria-label={t('area.apps.title')}>
              {items.map((app) => (
                <li key={app.id}>
                  <Card className={styles.card}>
                    <div className={styles.head}>
                      <RouterLink to={`/w/${ws}/apps/${app.slug}`} className={styles.link}><Text weight="semibold" size={400}>{app.name}</Text></RouterLink>
                      <StatusBadge status={app.enabled ? 'enabled' : 'disabled'} />
                    </div>
                    <div className={styles.row}>
                      <Text size={200}>{t(`apps.kind.${app.kind}`)}</Text>
                      <DesignKindLabel kind={app.design.kind} />
                      <Text size={200} className={styles.muted}>{app.design.slug}</Text>
                    </div>
                    <Text size={200}>{app.liveVersion !== undefined ? t('apps.liveVersion', { version: app.liveVersion }) : t('apps.notLive')}</Text>
                    <Text size={200} className={styles.muted}>{t('apps.changed', { when: formatRelative(app.updatedAt) })}</Text>
                    {app.kind === 'chat' && app.enabled && (
                      <RouterLink to={`/w/${ws}/apps/${app.slug}/chat`} className={styles.row} aria-label={t('apps.chatNamed', { name: app.name })}>
                        <ChatRegular aria-hidden />{t('apps.chat')}
                      </RouterLink>
                    )}
                  </Card>
                </li>
              ))}
            </ul>
          )}
      {creating && <NewAppDialog open={creating} onClose={() => setCreating(false)} />}
    </Page>
  );
}

export default function AppsArea() {
  return (
    <Routes>
      <Route index element={<AppsGrid />} />
      <Route path=":app/*" element={<AppPage />} />
    </Routes>
  );
}
