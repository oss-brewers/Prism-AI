// A solution (design 12, section 6.3; STU-SOL-2, STU-SOL-8): its designs grouped by kind with their state (draft, published version n, live in
// n apps), its apps, its releases and its settings. New design of a kind; Publish several, a release; Export; Save as a template of the
// workspace's gallery (an administrator); Delete, confirmed by name. Each design renamed, exported as a workflow document (a flow) or deleted.
// Share, for who may grant on it (L08, section 3.2): the people and groups that hold a role on the solution, which reaches its designs and apps.
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { AddRegular, ArrowExportRegular, BookAddRegular, CloudArrowUpRegular, DeleteRegular, RenameRegular, ShareRegular } from '@fluentui/react-icons';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, useNavigate, useParams, useSearchParams } from 'react-router';
import { api } from '@/api/client';
import { areaKey } from '@/api/keys';
import { useApps, useDesigns, useReleases, useSolution } from '@/api/hooks/solutions';
import type { App, Design, DesignKind, Release } from '@/api/pending';
import type { Shareable } from '@/api/sharing';
import { ShareDialog, useCanShare } from '@/forms/SharePanel';
import { formatRelative } from '@/lib/format';
import { usePreferences } from '@/lib/preferences';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { DesignKindLabel, kindVisuals } from '@/ui/DesignKind';
import { FormDialog, TypeToConfirmDialog } from '@/ui/Dialogs';
import { InlineEdit } from '@/ui/InlineEdit';
import { ActionMenu } from '@/ui/Menus';
import { Page } from '@/ui/Page';
import { Badge, Button, Card, Checkbox, Field, Input, makeStyles, Radio, RadioGroup, Subtitle1, Subtitle2, Tab, TabList, Text, Textarea, tokens } from '@/ui/primitives';
import { StatusBadge } from '@/ui/StatusBadge';
import { EmptyState, ErrorState, SkeletonBlock, SkeletonRows, useDelayed } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { DeleteDesignDialog, ExportWorkflowDialog, RenameDesignDialog } from './DesignDialogs';
import { SaveAsTemplateDialog } from './SaveAsTemplate';

const kinds: readonly DesignKind[] = ['agent', 'team', 'flow', 'context'];

const useStyles = makeStyles({
  tabs: { marginBlockEnd: tokens.spacingVerticalL },
  groups: { display: 'grid', gap: tokens.spacingVerticalXL },
  group: { display: 'grid', gap: tokens.spacingVerticalS },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXS },
  row: {
    display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalM, flexWrap: 'wrap', padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    border: `1px solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusMedium,
  },
  name: { flexGrow: 1, minWidth: '160px', display: 'grid' },
  link: { color: tokens.colorNeutralForeground1, textDecorationLine: 'none', fontWeight: tokens.fontWeightSemibold, ':hover': { textDecorationLine: 'underline' } },
  muted: { color: tokens.colorNeutralForeground3 },
  settings: { display: 'grid', gap: tokens.spacingVerticalL, maxWidth: '640px' },
  kinds: { display: 'grid', gap: tokens.spacingVerticalS },
  danger: { display: 'grid', gap: tokens.spacingVerticalS, padding: tokens.spacingHorizontalL, border: `1px solid ${tokens.colorPaletteRedBorder2}`, borderRadius: tokens.borderRadiusLarge },
});

type TabId = 'designs' | 'apps' | 'releases' | 'settings';

function DesignState({ design, apps }: { design: Design; apps: readonly App[] }) {
  const { t } = useTranslation();
  const live = apps.filter((a) => a.design.id === design.id && a.liveVersion !== undefined);
  if (live.length > 0) return <StatusBadge status="live" label={t('solution.liveIn', { count: live.length })} />;
  if (design.latestVersion !== undefined) return <Badge appearance="tint" color="brand">{t('solution.published', { version: design.latestVersion })}</Badge>;
  return <StatusBadge status="draft" />;
}

export function NewDesignDialog({ workspace, solution, open, initialKind, onClose }: {
  workspace: string; solution: string; open: boolean; initialKind?: DesignKind; onClose: () => void;
}) {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const client = useQueryClient();
  const [name, setName] = useState('');
  const [kind, setKind] = useState<DesignKind>(initialKind ?? 'agent');
  return (
    <FormDialog open={open} title={t('solution.newDesignTitle')} submitLabel={t('solution.createDesign')} submitDisabled={name.trim() === ''}
      onClose={() => { setName(''); onClose(); }}
      onSubmit={async () => {
        const design = (await api.POST('/api/v1/workspaces/{workspace}/solutions/{solution}/designs', {
          params: { path: { workspace, solution } }, body: { name: name.trim(), kind },
        })).data!;
        await Promise.all([client.invalidateQueries({ queryKey: areaKey(workspace, 'designs') }), client.invalidateQueries({ queryKey: areaKey(workspace, 'solutions') })]);
        void navigate(`/w/${workspace}/solutions/${solution}/designs/${design.slug}`);
      }}>
      <Field label={t('solution.kind')} required>
        <RadioGroup value={kind} onChange={(_, d) => setKind(d.value as DesignKind)} className={styles.kinds}>
          {kinds.map((k) => <Radio key={k} value={k} label={`${t(kindVisuals[k].text)} — ${t(`solution.kindHint.${k}`)}`} />)}
        </RadioGroup>
      </Field>
      <Field label={t('solution.designName')} required><Input value={name} onChange={(_, d) => setName(d.value)} /></Field>
    </FormDialog>
  );
}

function ReleaseDialog({ workspace, solution, designs, open, onClose }: {
  workspace: string; solution: string; designs: readonly Design[]; open: boolean; onClose: () => void;
}) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const notify = useNotify();
  const [chosen, setChosen] = useState<Set<string>>(new Set());
  const [notes, setNotes] = useState('');
  return (
    <FormDialog open={open} title={t('solution.releaseTitle')} submitLabel={t('solution.publish', { count: chosen.size })} submitDisabled={chosen.size === 0}
      onClose={() => { setChosen(new Set()); setNotes(''); onClose(); }}
      onSubmit={async () => {
        const picked = designs.filter((d) => chosen.has(d.id));
        // Each design is published as its draft stands now: its hash says which.
        const drafts = await Promise.all(picked.map(async (d) => (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft', {
          params: { path: { workspace, solution, design: d.slug } },
        })).data!));
        const result = (await api.POST('/api/v1/workspaces/{workspace}/solutions/{solution}/releases', {
          params: { path: { workspace, solution } },
          body: { designs: picked.map((d, i) => ({ design: d.slug, draftHash: drafts[i]!.documentHash })), ...(notes.trim() ? { notes: notes.trim() } : {}) },
        })).data!;
        await client.invalidateQueries({ queryKey: areaKey(workspace, 'designs') });
        notify.success(t('solution.released', { count: result.publications.length }));
      }}>
      <Text>{t('solution.releaseIntro')}</Text>
      <fieldset style={{ border: 0, padding: 0, margin: 0 }}>
        <legend><Text weight="semibold">{t('solution.releaseDesigns')}</Text></legend>
        {designs.map((d) => (
          <Checkbox key={d.id} label={`${d.name} (${t(kindVisuals[d.kind].text)})`} checked={chosen.has(d.id)}
            onChange={(_, data) => setChosen((s) => { const next = new Set(s); if (data.checked === true) next.add(d.id); else next.delete(d.id); return next; })} />
        ))}
      </fieldset>
      <Field label={t('form.optional', { label: t('solution.notes') })}><Textarea value={notes} onChange={(_, d) => setNotes(d.value)} /></Field>
    </FormDialog>
  );
}

// The solution's releases, newest first: each with its number, who published it and when, its notes and the version it gave each design.
function Releases({ workspace, solution, designs }: { workspace: string; solution: string; designs: readonly Design[] }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const releases = useReleases(workspace, solution);
  const skeleton = useDelayed(releases.isPending);
  if (releases.isError) return <ErrorState error={releases.error} onRetry={() => void releases.refetch()} />;
  if (releases.isPending) return skeleton ? <SkeletonRows rows={3} label={t('app.loading')} /> : null;
  const items: Release[] = releases.data.items;
  if (items.length === 0) return <Text className={styles.muted}>{t('solution.noReleases')}</Text>;
  const nameOf = (slug: string) => designs.find((d) => d.slug === slug)?.name ?? slug;
  return (
    <ul className={styles.list} aria-label={t('solution.releaseList')}>
      {items.map((r) => (
        <li key={r.id} className={styles.row}>
          <span className={styles.name}>
            <Text weight="semibold">{t('solution.releaseNumber', { number: r.number })}</Text>
            <Text size={200} className={styles.muted}>{t('solution.releasedBy', { when: formatRelative(r.publishedAt), name: r.publishedBy.name })}</Text>
            {r.notes && <Text size={200}>{r.notes}</Text>}
          </span>
          {r.publications.map((p) => (
            <RouterLink key={p.design} to={`designs/${p.design}`} className={styles.link}>{t('solution.releasedVersion', { design: nameOf(p.design), version: p.version })}</RouterLink>
          ))}
        </li>
      ))}
    </ul>
  );
}

function download(fileName: string, contentType: string, base64: string): void {
  const bytes = Uint8Array.from(atob(base64), (c) => c.charCodeAt(0));
  const url = URL.createObjectURL(new Blob([bytes], { type: contentType }));
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  link.click();
  setTimeout(() => URL.revokeObjectURL(url), 0);
}

export default function SolutionPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const client = useQueryClient();
  const notify = useNotify();
  const { solution: slug = '' } = useParams();
  const [params, setParams] = useSearchParams();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canBuild = atLeast(workspace.role, 'builder');
  // The workspace's own templates are the catalogue's: an administrator's or the owner's to add.
  const canManage = atLeast(workspace.role, 'admin');
  const solution = useSolution(ws, slug);
  const designs = useDesigns(ws, slug);
  const apps = useApps(ws);
  const addRecent = usePreferences((s) => s.addRecent);
  const [dialog, setDialog] = useState<'design' | 'release' | 'delete' | 'template' | null>(null);
  const [acting, setActing] = useState<{ design: Design; action: 'rename' | 'export' | 'delete' } | null>(null);
  const [designKind, setDesignKind] = useState<DesignKind>('agent');
  const [sharing, setSharing] = useState<Shareable | null>(null);
  const shareable: Shareable | undefined = solution.data ? { kind: 'solution', id: solution.data.id, name: solution.data.name } : undefined;
  const canShare = useCanShare(ws, workspace.role, shareable) === true;
  const tab = (params.get('tab') ?? 'designs') as TabId;
  const skeleton = useDelayed(solution.isPending);

  const name = solution.data?.name;
  useEffect(() => {
    if (name) addRecent({ id: `solutions:${slug}`, title: name, href: `/w/${ws}/solutions/${slug}`, kind: 'solutions' });
  }, [addRecent, name, slug, ws]);

  const rename = async (changes: { name?: string; description?: string }) => {
    await api.PATCH('/api/v1/workspaces/{workspace}/solutions/{solution}', { params: { path: { workspace: ws, solution: slug } }, body: changes });
    await client.invalidateQueries({ queryKey: areaKey(ws, 'solutions') });
  };
  const exporting = useMutation({
    mutationFn: async () => (await api.POST('/api/v1/workspaces/{workspace}/solutions/{solution}:export', { params: { path: { workspace: ws, solution: slug } }, body: {} })).data!,
    onSuccess: (operation) => {
      const file = operation.result as { fileName?: string; contentType?: string; blob?: string } | undefined;
      if (file?.blob && file.fileName) {
        download(file.fileName, file.contentType ?? 'application/octet-stream', file.blob);
        notify.success(t('solution.exported', { name: file.fileName }));
      } else notify.info(t('solution.exportQueued'));
    },
    onError: (e) => notify.error(e),
  });

  if (solution.isError) return <Page title={t('area.solutions.title')}><ErrorState error={solution.error} onRetry={() => void solution.refetch()} /></Page>;
  if (!solution.data) return skeleton ? <SkeletonBlock lines={6} label={t('app.loading')} /> : null;

  const all: Design[] = designs.data?.items ?? [];
  const appList: App[] = apps.data?.items ?? [];
  const ourApps = appList.filter((a) => all.some((d) => d.id === a.design.id));
  const newDesign = (k: DesignKind) => { setDesignKind(k); setDialog('design'); };

  return (
    <Page
      title={canBuild ? <InlineEdit value={solution.data.name} label={t('solutions.name')} onSave={(v) => rename({ name: v })} validate={(v) => (v === '' ? t('solutions.nameNeeded') : undefined)} /> : solution.data.name}
      documentTitle={solution.data.name}
      breadcrumbs={[{ label: t('area.solutions.title'), to: `/w/${ws}/solutions` }]}
      {...(canBuild ? {
        primary: <Button appearance="primary" icon={<AddRegular />} onClick={() => newDesign('agent')}>{t('solution.newDesign')}</Button>,
        secondary: all.length > 0 ? <Button icon={<CloudArrowUpRegular />} onClick={() => setDialog('release')}>{t('solution.publishSeveral')}</Button> : undefined,
      } : {})}
      more={[
        ...(canShare && shareable ? [{ id: 'share', label: t('sharing.share'), icon: <ShareRegular />, onSelect: () => setSharing(shareable) }] : []),
        ...(canBuild ? [
          { id: 'export', label: t('solution.export'), icon: <ArrowExportRegular />, onSelect: () => exporting.mutate() },
          ...(canManage && all.length > 0 ? [{ id: 'template', label: t('solution.saveTemplate.action'), icon: <BookAddRegular />, onSelect: () => setDialog('template') }] : []),
          { id: 'delete', label: t('solution.delete'), icon: <DeleteRegular />, danger: true, onSelect: () => setDialog('delete') },
        ] : []),
      ]}>
      <TabList className={styles.tabs} selectedValue={tab} aria-label={t('solution.sections')}
        onTabSelect={(_, d) => setParams((p) => { const next = new URLSearchParams(p); if (d.value === 'designs') next.delete('tab'); else next.set('tab', String(d.value)); return next; }, { replace: true })}>
        <Tab value="designs">{t('solution.designs')}</Tab>
        <Tab value="apps">{t('solution.apps')}</Tab>
        <Tab value="releases">{t('solution.releases')}</Tab>
        {canBuild && <Tab value="settings">{t('solution.settings')}</Tab>}
      </TabList>

      {tab === 'designs' && (all.length === 0 && !designs.isPending ? (
        <EmptyState title={t('solution.noDesigns')} body={t('solution.noDesignsBody')}
          action={canBuild ? kinds.map((k) => <Button key={k} onClick={() => newDesign(k)}>{t(`solution.new.${k}`)}</Button>) : undefined} />
      ) : (
        <div className={styles.groups}>
          {kinds.filter((k) => all.some((d) => d.kind === k)).map((k) => (
            <section key={k} className={styles.group} aria-labelledby={`kind-${k}`}>
              <Subtitle2 as="h2" id={`kind-${k}`}><DesignKindLabel kind={k} /></Subtitle2>
              <ul className={styles.list}>
                {all.filter((d) => d.kind === k).map((d) => (
                  <li key={d.id} className={styles.row}>
                    <span className={styles.name}>
                      <RouterLink to={`designs/${d.slug}`} className={styles.link}>{d.name}</RouterLink>
                      <Text size={200} className={styles.muted}>{t('solution.designChanged', { when: formatRelative(d.updatedAt), name: d.updatedBy.name })}</Text>
                    </span>
                    <DesignState design={d} apps={appList} />
                    <ActionMenu label={t('solution.designActions.menu', { name: d.name })} actions={[
                      ...(canBuild ? [{ id: 'rename', label: t('solution.designActions.rename'), icon: <RenameRegular />, onSelect: () => setActing({ design: d, action: 'rename' }) }] : []),
                      ...(d.kind === 'flow' ? [{ id: 'export-workflow', label: t('solution.workflowExport.action'), icon: <ArrowExportRegular />, onSelect: () => setActing({ design: d, action: 'export' }) }] : []),
                      ...(canBuild ? [{ id: 'delete', label: t('solution.designActions.delete'), icon: <DeleteRegular />, danger: true, onSelect: () => setActing({ design: d, action: 'delete' }) }] : []),
                    ]} />
                  </li>
                ))}
              </ul>
            </section>
          ))}
        </div>
      ))}

      {tab === 'apps' && (ourApps.length === 0 ? <EmptyState title={t('solution.noApps')} body={t('solution.noAppsBody')} /> : (
        <ul className={styles.list} aria-label={t('solution.apps')}>
          {ourApps.map((a) => (
            <li key={a.id} className={styles.row}>
              <span className={styles.name}>
                <RouterLink to={`/w/${ws}/apps/${a.slug}`} className={styles.link}>{a.name}</RouterLink>
                <Text size={200} className={styles.muted}>{t('solution.appOf', { design: all.find((d) => d.id === a.design.id)?.name ?? a.design.slug })}</Text>
              </span>
              {a.liveVersion !== undefined && <StatusBadge status="live" label={t('home.apps.live', { version: a.liveVersion })} />}
              <StatusBadge status={a.enabled ? 'enabled' : 'disabled'} />
            </li>
          ))}
        </ul>
      ))}

      {tab === 'releases' && (
        <Card>
          <Subtitle1 as="h2">{t('solution.releases')}</Subtitle1>
          <Text>{t('solution.releasesIntro')}</Text>
          {canBuild && all.length > 0 && <span><Button icon={<CloudArrowUpRegular />} onClick={() => setDialog('release')}>{t('solution.publishSeveral')}</Button></span>}
          <Releases workspace={ws} solution={slug} designs={all} />
        </Card>
      )}

      {tab === 'settings' && canBuild && (
        <div className={styles.settings}>
          <Field label={t('solutions.description')}>
            <InlineEdit value={solution.data.description ?? ''} label={t('solutions.description')} onSave={(v) => rename({ description: v })} />
          </Field>
          <div className={styles.danger}>
            <Text weight="semibold">{t('solution.delete')}</Text>
            <Text>{t('solution.deleteIntro')}</Text>
            <span><Button icon={<DeleteRegular />} onClick={() => setDialog('delete')}>{t('solution.delete')}</Button></span>
          </div>
        </div>
      )}

      <NewDesignDialog key={designKind} workspace={ws} solution={slug} open={dialog === 'design'} initialKind={designKind} onClose={() => setDialog(null)} />
      <ReleaseDialog workspace={ws} solution={slug} designs={all} open={dialog === 'release'} onClose={() => setDialog(null)} />
      <RenameDesignDialog key={acting?.action === 'rename' ? acting.design.id : 'rename'} workspace={ws} solution={slug} design={acting?.action === 'rename' ? acting.design : null} onClose={() => setActing(null)} />
      <ExportWorkflowDialog workspace={ws} solution={slug} design={acting?.action === 'export' ? acting.design : null} onClose={() => setActing(null)} />
      <DeleteDesignDialog workspace={ws} solution={slug} design={acting?.action === 'delete' ? acting.design : null} apps={appList} onClose={() => setActing(null)} />
      {canManage && <SaveAsTemplateDialog workspace={ws} solution={solution.data} open={dialog === 'template'} onClose={() => setDialog(null)} />}
      <ShareDialog workspace={ws} resource={sharing} onClose={() => setSharing(null)} />
      <TypeToConfirmDialog open={dialog === 'delete'} expected={solution.data.slug} title={t('solution.deleteTitle', { name: solution.data.name })} confirmLabel={t('solution.delete')}
        onClose={() => setDialog(null)}
        onConfirm={async () => {
          await api.DELETE('/api/v1/workspaces/{workspace}/solutions/{solution}', { params: { path: { workspace: ws, solution: slug } } });
          await client.invalidateQueries({ queryKey: areaKey(ws, 'solutions') });
          notify.success(t('solution.deleted', { name: solution.data!.name }));
          void navigate(`/w/${ws}/solutions`);
        }}>
        <Text>{t('solution.deleteBody', { count: all.length, apps: ourApps.length })}</Text>
      </TypeToConfirmDialog>
    </Page>
  );
}
