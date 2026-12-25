// Choosing and creating a workspace (design 12, section 6.1; STU-WSP-1, STU-WSP-3): the person's workspaces with their roles and states, and
// "Create workspace". A creation is an operation of minutes, followed through GET /provisioning until the workspace is active; a failed step
// says what failed, when it will be tried again, and offers Retry. It can be left and found again at /workspaces/{workspace}/setup.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AddRegular, ChevronRightRegular, PeopleRegular } from '@fluentui/react-icons';
import { useEffect, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, Route, Routes, useNavigate, useParams } from 'react-router';
import { z } from 'zod';
import { api } from '@/api/client';
import { key, outsideWorkspace } from '@/api/keys';
import type { Operation, Workspace } from '@/api/pending';
import { TextField } from '@/forms/fields';
import { StudioFormView } from '@/forms/StudioFormView';
import { useStudioForm } from '@/forms/useStudioForm';
import { formatDateTime } from '@/lib/format';
import type { TextKey } from '@/i18n/i18n';
import { OperationCard, type OperationStep } from '@/ui/OperationCard';
import { Button, Card, Link, makeStyles, Text, Title3, tokens } from '@/ui/primitives';
import { asStatus, StatusBadge } from '@/ui/StatusBadge';
import { EmptyState, ErrorState, SkeletonBlock, useDelayed } from '@/ui/States';

/** How often a creation is read again; a test sets it shorter. */
export const timing = { provisioningPollMs: 1500 };

const useStyles = makeStyles({
  root: { display: 'grid', placeItems: 'center', minHeight: '100dvh', padding: tokens.spacingHorizontalL, backgroundColor: tokens.colorNeutralBackground2 },
  card: { maxWidth: '560px', width: '100%', display: 'grid', gap: tokens.spacingVerticalL, padding: tokens.spacingHorizontalXXL, boxSizing: 'border-box' },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXS },
  item: {
    display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalM, padding: tokens.spacingHorizontalM, borderRadius: tokens.borderRadiusMedium,
    border: `1px solid ${tokens.colorNeutralStroke2}`, textDecorationLine: 'none', color: tokens.colorNeutralForeground1,
    ':hover': { backgroundColor: tokens.colorNeutralBackground1Hover },
    ':focus-visible': { outline: `2px solid ${tokens.colorStrokeFocus2}` },
  },
  name: { flexGrow: 1, display: 'grid', minWidth: 0 },
  role: { color: tokens.colorNeutralForeground3 },
  actions: { display: 'flex', gap: tokens.spacingHorizontalS, justifyContent: 'flex-end', flexWrap: 'wrap' },
  error: { color: tokens.colorPaletteRedForeground1 },
});

const roleText: Record<string, TextKey> = { owner: 'role.owner', admin: 'role.admin', builder: 'role.builder', viewer: 'role.viewer' };

const stepText: Record<string, TextKey> = {
  studio: 'workspaces.step.studio', agents: 'workspaces.step.agents', gateway: 'workspaces.step.gateway', runs: 'workspaces.step.runs',
  context: 'workspaces.step.context', audit: 'workspaces.step.audit', active: 'workspaces.step.active',
};

function useMeQuery() {
  return useQuery({
    queryKey: key(outsideWorkspace, 'me'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/me', { signal })).data!,
  });
}

function Frame({ children }: { children: ReactNode }) {
  const styles = useStyles();
  return (
    <main className={styles.root}>
      <Card className={styles.card}>{children}</Card>
    </main>
  );
}

function Choose() {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const me = useMeQuery();
  const states = useQuery({
    queryKey: key(outsideWorkspace, 'workspaces'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces', { signal, params: { query: { limit: 200 } } })).data?.items ?? [],
  });
  const loading = useDelayed(me.isPending);
  useEffect(() => { document.title = t('page.documentTitle', { title: t('workspaces.title') }); }, [t]);
  if (me.isError) return <ErrorState error={me.error} onRetry={() => void me.refetch()} />;
  if (!me.data) return loading ? <SkeletonBlock lines={4} label={t('app.loading')} /> : null;
  const stateOf = (slug: string) => (states.data as Workspace[] | undefined)?.find((w) => w.slug === slug)?.state;
  return (
    <>
      <Title3 as="h1">{t('workspaces.title')}</Title3>
      {me.data.workspaces.length === 0 ? (
        <EmptyState icon={PeopleRegular} compact title={t('guard.noWorkspaces')}
          body={me.data.canCreateWorkspaces ? t('workspaces.noneCreate') : t('guard.noWorkspacesBody')} />
      ) : (
        <ul className={styles.list} aria-label={t('workspaces.title')}>
          {me.data.workspaces.map((w) => {
            const state = stateOf(w.slug);
            const status = state && state !== 'active' ? asStatus(state) : undefined;
            return (
              <li key={w.slug}>
                <RouterLink to={`/w/${w.slug}`} className={styles.item}>
                  <span className={styles.name}>
                    <Text weight="semibold">{w.name}</Text>
                    <Text size={200} className={styles.role}>{t(roleText[w.role] ?? 'role.viewer')}</Text>
                  </span>
                  {status && <StatusBadge status={status} />}
                  <ChevronRightRegular aria-hidden />
                </RouterLink>
              </li>
            );
          })}
        </ul>
      )}
      {me.data.canCreateWorkspaces && (
        <div className={styles.actions}>
          <Button as="a" href="/workspaces/new" appearance={me.data.workspaces.length === 0 ? 'primary' : 'secondary'} icon={<AddRegular />}
            onClick={(e) => { if (!e.ctrlKey && !e.metaKey) { e.preventDefault(); void navigate('/workspaces/new'); } }}>
            {t('workspaces.create')}
          </Button>
        </div>
      )}
    </>
  );
}

export function slugify(name: string): string {
  return name.normalize('NFD').replace(/\p{Diacritic}/gu, '').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 40);
}

function Create() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const client = useQueryClient();
  const schema = z.object({
    name: z.string().trim().min(1, t('workspaces.nameNeeded')).max(80),
    slug: z.string().regex(/^[a-z0-9][a-z0-9-]{1,39}$/, t('workspaces.slugRule')),
  });
  const studio = useStudioForm(schema, {
    defaultValues: { name: '', slug: '' },
    recoveryKey: 'create-workspace',
    onSubmit: async (values, { idempotencyKey }) => {
      await api.POST('/api/v1/workspaces', { body: { name: values.name.trim(), slug: values.slug }, headers: { 'Idempotency-Key': idempotencyKey } });
      await client.invalidateQueries({ queryKey: [outsideWorkspace] });
      void navigate(`/workspaces/${values.slug}/setup`, { replace: true });
    },
  });
  const { watch, setValue, getFieldState } = studio.form;
  useEffect(() => {
    // The address follows the name until the person changes it.
    const subscription = watch((values, change) => {
      if (change.name === 'name' && !getFieldState('slug').isDirty) setValue('slug', slugify(values.name ?? ''), { shouldValidate: values.name !== '' });
    });
    return () => subscription.unsubscribe();
  }, [watch, setValue, getFieldState]);
  useEffect(() => { document.title = t('page.documentTitle', { title: t('workspaces.createTitle') }); }, [t]);
  return (
    <>
      <Title3 as="h1">{t('workspaces.createTitle')}</Title3>
      <Text>{t('workspaces.createIntro')}</Text>
      <StudioFormView studio={studio} submitLabel={t('workspaces.createSubmit')} label={t('workspaces.createTitle')} onCancel={() => void navigate('/workspaces')}>
        <TextField name="name" label={t('workspaces.name')} />
        <TextField name="slug" label={t('workspaces.slug')} help={t('workspaces.slugHelp')} />
      </StudioFormView>
    </>
  );
}

function asStep(step: { step: string; outcome: string }, t: (k: TextKey) => string): OperationStep {
  const known = stepText[step.step];
  return {
    name: known ? t(known) : step.step,
    state: step.outcome === 'done' ? 'succeeded' : step.outcome === 'failed' ? 'failed' : 'running',
  };
}

function Setup() {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const client = useQueryClient();
  const { workspace = '' } = useParams();
  const me = useMeQuery();
  const name = me.data?.workspaces.find((w) => w.slug === workspace)?.name ?? workspace;
  const provisioning = useQuery({
    queryKey: key(workspace, 'provisioning'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/provisioning', { signal, params: { path: { workspace } } })).data!,
    refetchInterval: (query) => (query.state.data?.state === 'active' ? false : timing.provisioningPollMs),
    staleTime: 0,
  });
  const retry = useMutation({
    mutationFn: async () => { await api.POST('/api/v1/workspaces/{workspace}/provisioning:retry', { params: { path: { workspace } } }); },
    onSuccess: () => void client.invalidateQueries({ queryKey: key(workspace, 'provisioning') }),
  });
  const active = provisioning.data?.state === 'active';
  useEffect(() => {
    if (active) void client.invalidateQueries({ queryKey: [outsideWorkspace] });
  }, [active, client]);
  useEffect(() => { document.title = t('page.documentTitle', { title: t('workspaces.setupTitle', { name }) }); }, [name, t]);

  if (provisioning.isError) return <ErrorState error={provisioning.error} onRetry={() => void provisioning.refetch()} />;
  const data = provisioning.data;
  const steps = (data?.operation?.steps ?? []).map((s) => asStep(s, t));
  const failedStep = data?.operation?.steps.find((s) => s.outcome === 'failed');
  const failedTarget = data?.targets?.find((x) => x.state === 'failed');
  const state: Operation['state'] = active ? 'succeeded' : failedStep ? 'failed' : 'running';
  return (
    <>
      <Title3 as="h1">{t('workspaces.setupTitle', { name })}</Title3>
      <Text>{active ? t('workspaces.ready', { name }) : t('workspaces.settingUp')}</Text>
      <OperationCard title={t('workspaces.operation')} operation={{ state, steps }} />
      {failedStep && (
        <div role="alert">
          <Text className={styles.error}>{failedStep.detail ?? t('workspaces.stepFailed')}</Text>
          {failedTarget?.nextAttemptAt && <Text block>{t('workspaces.nextAttempt', { time: formatDateTime(failedTarget.nextAttemptAt) })}</Text>}
        </div>
      )}
      <div className={styles.actions}>
        <Link as="button" type="button" onClick={() => void navigate('/workspaces')}>{t('workspaces.backToList')}</Link>
        {failedStep && <Button onClick={() => retry.mutate()} disabled={retry.isPending}>{t('common.retry')}</Button>}
        {active && <Button appearance="primary" onClick={() => void navigate(`/w/${workspace}`)}>{t('workspaces.open', { name })}</Button>}
      </div>
    </>
  );
}

export default function WorkspacesPage() {
  return (
    <Frame>
      <Routes>
        <Route index element={<Choose />} />
        <Route path="new" element={<Create />} />
        <Route path=":workspace/setup" element={<Setup />} />
      </Routes>
    </Frame>
  );
}
