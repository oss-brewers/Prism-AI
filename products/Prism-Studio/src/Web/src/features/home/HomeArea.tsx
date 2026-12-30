// Home (design 12, section 6.2; STU-UX-1): getting started, whose items tick themselves from the workspace's state and which can be dismissed;
// what waits for me, decidable from here; what I opened recently; the apps I use; and the gallery's templates, each with "Use template".
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AppsRegular, CheckmarkCircleFilled, CircleRegular, DismissRegular, HistoryRegular, MailInboxRegular, SparkleRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, useNavigate } from 'react-router';
import { api } from '@/api/client';
import { areaKey, key } from '@/api/keys';
import { useAllDesigns, useApps, useCreateFromTemplate, useGallery, useModels, useSolutions } from '@/api/hooks/solutions';
import type { App, GalleryTemplate } from '@/api/pending';
import { formatRelative } from '@/lib/format';
import { usePreferences } from '@/lib/preferences';
import { atLeast, useRequiredWorkspace, useSignedIn } from '@/lib/session';
import { DesignKindLabel } from '@/ui/DesignKind';
import { FormDialog } from '@/ui/Dialogs';
import { Page } from '@/ui/Page';
import { Badge, Button, Card, CardHeader, Field, Input, makeStyles, Subtitle1, Text, tokens, Tooltip } from '@/ui/primitives';
import { StatusBadge } from '@/ui/StatusBadge';
import { EmptyState, Loadable } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { isWorkspaceTemplate, RemoveTemplateButton, RemoveTemplateDialog, WorkspaceTemplateBadge } from '@/forms/GalleryTemplates';
import { mappingOf, TemplateShortForm } from '@/forms/TemplateShortForm';

const useStyles = makeStyles({
  sections: { display: 'grid', gap: tokens.spacingVerticalXXL },
  section: { display: 'grid', gap: tokens.spacingVerticalM },
  head: { display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: tokens.spacingHorizontalM },
  cards: { display: 'grid', gap: tokens.spacingHorizontalM, gridTemplateColumns: 'repeat(auto-fill, minmax(240px, 1fr))' },
  card: { display: 'grid', gap: tokens.spacingVerticalS, alignContent: 'start' },
  link: { color: 'inherit', textDecorationLine: 'none', ':hover': { textDecorationLine: 'underline' } },
  steps: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  step: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalM },
  done: { color: tokens.colorPaletteGreenForeground1, fontSize: '20px' },
  todo: { color: tokens.colorNeutralForeground3, fontSize: '20px' },
  doneText: { textDecorationLine: 'line-through', color: tokens.colorNeutralForeground3 },
  grow: { flexGrow: 1 },
  muted: { color: tokens.colorNeutralForeground3 },
  waiting: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  item: {
    display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalM, flexWrap: 'wrap', padding: tokens.spacingHorizontalM,
    border: `1px solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusMedium,
  },
  itemText: { flexGrow: 1, display: 'grid', minWidth: '200px' },
  actions: { display: 'flex', gap: tokens.spacingHorizontalS },
});

function GettingStarted({ workspace }: { workspace: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const dismissed = usePreferences((s) => s.dismissed[`getting-started:${workspace}`] === true);
  const dismiss = usePreferences((s) => s.dismiss);
  const models = useModels(workspace);
  const solutions = useSolutions(workspace);
  const { designs, pending } = useAllDesigns(workspace, solutions.data?.items);
  const apps = useApps(workspace);
  if (dismissed || models.isPending || solutions.isPending || pending || apps.isPending) return null;
  const steps = [
    { id: 'model', text: t('home.start.model'), done: (models.data?.items.length ?? 0) > 0, to: `/w/${workspace}/catalogue` },
    { id: 'agent', text: t('home.start.agent'), done: designs.some((d) => d.kind === 'agent'), to: `/w/${workspace}/solutions` },
    { id: 'app', text: t('home.start.app'), done: (apps.data?.items.length ?? 0) > 0, to: `/w/${workspace}/apps` },
  ];
  if (steps.every((s) => s.done)) return null;
  const count = steps.filter((s) => s.done).length;
  return (
    <section className={styles.section} aria-labelledby="start-heading">
      <Card>
        <CardHeader
          header={<Subtitle1 as="h2" id="start-heading">{t('home.start.title')}</Subtitle1>}
          description={<Text className={styles.muted}>{t('home.start.progress', { count, total: steps.length })}</Text>}
          action={
            <Tooltip content={t('home.start.dismiss')} relationship="label">
              <Button appearance="subtle" icon={<DismissRegular />} onClick={() => dismiss(`getting-started:${workspace}`)} />
            </Tooltip>
          } />
        <ol className={styles.steps}>
          {steps.map((s) => (
            <li key={s.id} className={styles.step} data-done={s.done}>
              {s.done ? <CheckmarkCircleFilled className={styles.done} aria-hidden /> : <CircleRegular className={styles.todo} aria-hidden />}
              <Text className={s.done ? styles.doneText : styles.grow}>{s.text}</Text>
              <span className={styles.grow} />
              {s.done ? <Text size={200} className={styles.muted}>{t('home.start.done')}</Text> : <RouterLink to={s.to}>{t('home.start.go')}</RouterLink>}
            </li>
          ))}
        </ol>
      </Card>
    </section>
  );
}

interface InboxItem {
  id: string;
  kind: string;
  runId: string;
  request?: { title?: string; details?: string } | null;
  raisedAt?: string;
  canDecide?: boolean;
}

function WaitingForMe({ workspace }: { workspace: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const listKey = key(workspace, 'inbox', 'home');
  const inbox = useQuery({
    queryKey: listKey,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/inbox', { signal, params: { path: { workspace }, query: { limit: 5 } } })).data!,
  });
  const decide = useMutation({
    mutationFn: async ({ item, decision }: { item: InboxItem; decision: 'approve' | 'reject' }) => {
      await api.POST('/api/v1/workspaces/{workspace}/inbox/{id}/decision', { params: { path: { workspace, id: item.id } }, body: { decision } });
    },
    onMutate: async ({ item }) => {
      await client.cancelQueries({ queryKey: listKey });
      const before = client.getQueryData<{ items: InboxItem[] }>(listKey);
      client.setQueryData<{ items: InboxItem[] }>(listKey, (page) => page && { ...page, items: page.items.filter((i) => i.id !== item.id) });
      return { before };
    },
    onSuccess: (_d, { decision }) => notify.success(decision === 'approve' ? t('home.waiting.approved') : t('home.waiting.rejected')),
    onError: (error, _v, context) => {
      if (context?.before) client.setQueryData(listKey, context.before);
      notify.error(error);
    },
    onSettled: () => void client.invalidateQueries({ queryKey: areaKey(workspace, 'inbox') }),
  });
  return (
    <section className={styles.section} aria-labelledby="waiting-heading">
      <div className={styles.head}>
        <Subtitle1 as="h2" id="waiting-heading">{t('home.waiting.title')}</Subtitle1>
        <RouterLink to={`/w/${workspace}/inbox`}>{t('home.waiting.all')}</RouterLink>
      </div>
      <Loadable query={inbox} loadingLabel={t('home.waiting.title')}>
        {(page) => {
          const items = (page.items as InboxItem[]).slice(0, 5);
          if (items.length === 0) return <EmptyState icon={MailInboxRegular} compact title={t('home.waiting.none')} />;
          return (
            <ul className={styles.waiting}>
              {items.map((item) => {
                const title = item.request?.title ?? item.request?.details ?? t('home.waiting.untitled');
                return (
                  <li key={item.id} className={styles.item}>
                    <span className={styles.itemText}>
                      <Text weight="semibold">{title}</Text>
                      {item.raisedAt && <Text size={200} className={styles.muted}>{t('home.waiting.raised', { when: formatRelative(item.raisedAt) })}</Text>}
                    </span>
                    {item.canDecide !== false && (
                      <span className={styles.actions}>
                        <Button appearance="primary" onClick={() => decide.mutate({ item, decision: 'approve' })} aria-label={t('home.waiting.approveItem', { title })}>{t('home.waiting.approve')}</Button>
                        <Button onClick={() => decide.mutate({ item, decision: 'reject' })} aria-label={t('home.waiting.rejectItem', { title })}>{t('home.waiting.reject')}</Button>
                      </span>
                    )}
                  </li>
                );
              })}
            </ul>
          );
        }}
      </Loadable>
    </section>
  );
}

function Recent({ workspace }: { workspace: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const recent = usePreferences((s) => s.recent).filter((r) => r.href.startsWith(`/w/${workspace}/`) && (r.kind === 'designs' || r.kind === 'apps' || r.kind === 'solutions'));
  return (
    <section className={styles.section} aria-labelledby="recent-heading">
      <Subtitle1 as="h2" id="recent-heading">{t('home.recent.title')}</Subtitle1>
      {recent.length === 0 ? <EmptyState icon={HistoryRegular} compact title={t('home.recent.none')} body={t('home.recent.noneBody')} /> : (
        <ul className={styles.cards} aria-label={t('home.recent.title')}>
          {recent.map((r) => (
            <li key={r.id} className={styles.card}>
              <Card>
                <RouterLink to={r.href} className={styles.link}><Text weight="semibold">{r.title}</Text></RouterLink>
                <Text size={200} className={styles.muted}>{r.kind === 'apps' ? t('home.recent.app') : r.kind === 'designs' ? t('home.recent.design') : t('home.recent.solution')}</Text>
              </Card>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

function MyApps({ workspace }: { workspace: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const apps = useApps(workspace);
  return (
    <section className={styles.section} aria-labelledby="apps-heading">
      <div className={styles.head}>
        <Subtitle1 as="h2" id="apps-heading">{t('home.apps.title')}</Subtitle1>
        <RouterLink to={`/w/${workspace}/apps`}>{t('home.apps.all')}</RouterLink>
      </div>
      <Loadable query={apps} loadingLabel={t('home.apps.title')}>
        {(page) => {
          const items = (page.items as App[]).filter((a) => a.enabled).slice(0, 4);
          if (items.length === 0) return <EmptyState icon={AppsRegular} compact title={t('home.apps.none')} body={t('home.apps.noneBody')} />;
          return (
            <ul className={styles.cards} aria-label={t('home.apps.title')}>
              {items.map((a) => (
                <li key={a.id}>
                  <Card className={styles.card}>
                    <RouterLink to={`/w/${workspace}/apps/${a.slug}`} className={styles.link}><Text weight="semibold">{a.name}</Text></RouterLink>
                    <span><Badge appearance="outline">{t(`home.apps.kind.${a.kind}`)}</Badge></span>
                    {a.liveVersion !== undefined && <StatusBadge status="live" label={t('home.apps.live', { version: a.liveVersion })} />}
                  </Card>
                </li>
              ))}
            </ul>
          );
        }}
      </Loadable>
    </section>
  );
}

function Gallery({ workspace, canBuild, canManage }: { workspace: string; canBuild: boolean; canManage: boolean }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const gallery = useGallery(workspace);
  const create = useCreateFromTemplate(workspace);
  const [chosen, setChosen] = useState<GalleryTemplate | null>(null);
  const [name, setName] = useState('');
  const [model, setModel] = useState('');
  const [binding, setBinding] = useState('');
  const [removing, setRemoving] = useState<GalleryTemplate | null>(null);
  return (
    <section className={styles.section} aria-labelledby="gallery-heading">
      <Subtitle1 as="h2" id="gallery-heading">{t('home.gallery.title')}</Subtitle1>
      <Loadable query={gallery} loadingLabel={t('home.gallery.title')}>
        {(page) => (
          <ul className={styles.cards} aria-label={t('home.gallery.title')}>
            {page.items.map((template) => (
              <li key={template.id}>
                <Card className={styles.card}>
                  <span><DesignKindLabel kind={template.kind} /> <WorkspaceTemplateBadge template={template} /></span>
                  <Text weight="semibold">{template.name}</Text>
                  <Text size={200} className={styles.muted}>{template.description}</Text>
                  {(canBuild || (canManage && isWorkspaceTemplate(template))) && (
                    <span>
                      {canBuild && (
                        <Button icon={<SparkleRegular />} onClick={() => { setName(template.name); setModel(''); setBinding(''); setChosen(template); }}
                          aria-label={t('home.gallery.useNamed', { name: template.name })}>
                          {t('home.gallery.use')}
                        </Button>
                      )}
                      {canManage && isWorkspaceTemplate(template) && <RemoveTemplateButton template={template} onRemove={setRemoving} />}
                    </span>
                  )}
                </Card>
              </li>
            ))}
          </ul>
        )}
      </Loadable>
      <FormDialog open={chosen !== null} title={t('home.gallery.dialogTitle', { name: chosen?.name ?? '' })} submitLabel={t('home.gallery.create')}
        submitDisabled={name.trim() === '' || create.isPending} onClose={() => setChosen(null)}
        onSubmit={async () => {
          if (!chosen) return;
          const solution = await create.mutateAsync({ template: chosen.id, name: name.trim(), mapping: mappingOf(chosen, model, binding) });
          void navigate(`/w/${workspace}/solutions/${solution.slug}`);
        }}>
        <Text>{chosen?.description}</Text>
        <Field label={t('home.gallery.name')} required>
          <Input value={name} onChange={(_, d) => setName(d.value)} />
        </Field>
        <TemplateShortForm workspace={workspace} template={chosen} model={model} binding={binding} onModel={setModel} onBinding={setBinding} />
      </FormDialog>
      <RemoveTemplateDialog workspace={workspace} template={removing} onClose={() => setRemoving(null)} />
    </section>
  );
}

export default function HomeArea() {
  const { t } = useTranslation();
  const styles = useStyles();
  const me = useSignedIn();
  const workspace = useRequiredWorkspace();
  const canBuild = atLeast(workspace.role, 'builder');
  const canManage = atLeast(workspace.role, 'admin');
  const first = me.name.split(' ')[0] ?? me.name;
  return (
    <Page title={t('area.home.title')}>
      <div className={styles.sections}>
        <Text size={500} weight="semibold">{t('home.greeting', { name: first })}</Text>
        {canBuild && <GettingStarted workspace={workspace.slug} />}
        <WaitingForMe workspace={workspace.slug} />
        <Recent workspace={workspace.slug} />
        <MyApps workspace={workspace.slug} />
        <Gallery workspace={workspace.slug} canBuild={canBuild} canManage={canManage} />
      </div>
    </Page>
  );
}
