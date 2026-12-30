// Solutions (design 12, section 6.3; STU-SOL-1): a grid of cards (name, description, designs by kind, last change) or a list; search in the
// address; New solution, From template, and Import by dropping or choosing a package.
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { AddRegular, ArrowImportRegular, GridRegular, SparkleRegular, TextBulletListLtrRegular, WrenchRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, useNavigate } from 'react-router';
import { api, idempotencyKey } from '@/api/client';
import { areaKey } from '@/api/keys';
import { useAllDesigns, useCreateFromTemplate, useGallery, useSolutions } from '@/api/hooks/solutions';
import type { Design, DesignKind, GalleryTemplate, Solution } from '@/api/pending';
import { formatRelative } from '@/lib/format';
import { matchScore } from '@/lib/match';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { useUrlState } from '@/lib/urlState';
import { DataTable, type DataColumn } from '@/ui/DataTable';
import { kindVisuals } from '@/ui/DesignKind';
import { FormDialog } from '@/ui/Dialogs';
import { DropZone } from '@/ui/DropZone';
import { FilterBar } from '@/ui/FilterBar';
import { Page } from '@/ui/Page';
import { Button, Card, Field, Input, makeStyles, Radio, RadioGroup, Text, Textarea, tokens, ToggleButton, Tooltip } from '@/ui/primitives';
import { EmptyState, ErrorState, SkeletonRows, useDelayed } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { isWorkspaceTemplate, RemoveTemplateButton, RemoveTemplateDialog } from '@/forms/GalleryTemplates';
import { mappingOf, TemplateShortForm } from '@/forms/TemplateShortForm';

export const packageTypes = ['.json', '.zip', 'application/json', 'application/zip'] as const;
export const packageLimit = 20 * 1024 * 1024;
const kinds: readonly DesignKind[] = ['agent', 'team', 'flow', 'context'];

const useStyles = makeStyles({
  toolbar: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalM, justifyContent: 'space-between', flexWrap: 'wrap', marginBlockEnd: tokens.spacingVerticalM },
  views: { display: 'flex', gap: tokens.spacingHorizontalXXS },
  cards: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingHorizontalM, gridTemplateColumns: 'repeat(auto-fill, minmax(280px, 1fr))' },
  card: { display: 'grid', gap: tokens.spacingVerticalS, height: '100%', boxSizing: 'border-box' },
  link: { color: tokens.colorNeutralForeground1, textDecorationLine: 'none', ':hover': { textDecorationLine: 'underline' } },
  muted: { color: tokens.colorNeutralForeground3 },
  counts: { display: 'flex', gap: tokens.spacingHorizontalM, flexWrap: 'wrap' },
  count: { display: 'inline-flex', alignItems: 'center', gap: tokens.spacingHorizontalXXS },
  templates: { display: 'grid', gap: tokens.spacingVerticalS },
  ownTemplates: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXXS },
  ownTemplate: { display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: tokens.spacingHorizontalS },
});

function KindCounts({ designs }: { designs: readonly Design[] }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const present = kinds.filter((k) => designs.some((d) => d.kind === k));
  if (present.length === 0) return <Text size={200} className={styles.muted}>{t('solutions.noDesigns')}</Text>;
  return (
    <span className={styles.counts}>
      {present.map((k) => {
        const Icon = kindVisuals[k].icon;
        const n = designs.filter((d) => d.kind === k).length;
        return (
          <span key={k} className={styles.count}>
            <Icon aria-hidden style={{ color: kindVisuals[k].colour }} />
            <Text size={200}>{t(`solutions.count.${k}`, { count: n })}</Text>
          </span>
        );
      })}
    </span>
  );
}

export function NewSolutionDialog({ workspace, open, onClose }: { workspace: string; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const client = useQueryClient();
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [key, setKey] = useState(idempotencyKey);
  return (
    <FormDialog open={open} title={t('solutions.newTitle')} submitLabel={t('solutions.create')} submitDisabled={name.trim() === ''}
      onClose={() => { setName(''); setDescription(''); setKey(idempotencyKey()); onClose(); }}
      onSubmit={async () => {
        const created = (await api.POST('/api/v1/workspaces/{workspace}/solutions', {
          params: { path: { workspace } }, body: { name: name.trim(), ...(description.trim() ? { description: description.trim() } : {}) }, headers: { 'Idempotency-Key': key },
        })).data!;
        await client.invalidateQueries({ queryKey: areaKey(workspace, 'solutions') });
        void navigate(`/w/${workspace}/solutions/${created.slug}`);
      }}>
      <Field label={t('solutions.name')} required><Input value={name} onChange={(_, d) => setName(d.value)} /></Field>
      <Field label={t('form.optional', { label: t('solutions.description') })}><Textarea value={description} onChange={(_, d) => setDescription(d.value)} /></Field>
    </FormDialog>
  );
}

export function TemplateDialog({ workspace, open, onClose }: { workspace: string; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const gallery = useGallery(workspace);
  const create = useCreateFromTemplate(workspace);
  const [chosen, setChosen] = useState('');
  const [name, setName] = useState('');
  const [model, setModel] = useState('');
  const [binding, setBinding] = useState('');
  const [removing, setRemoving] = useState<GalleryTemplate | null>(null);
  // An administrator removes the workspace's own templates here too.
  const canManage = atLeast(useRequiredWorkspace().role, 'admin');
  const templates: GalleryTemplate[] = gallery.data?.items ?? [];
  const template = templates.find((tpl) => tpl.id === chosen);
  const own = canManage ? templates.filter(isWorkspaceTemplate) : [];
  return (
    <FormDialog open={open} title={t('solutions.templateTitle')} submitLabel={t('solutions.create')} submitDisabled={chosen === '' || name.trim() === ''}
      onClose={() => { setChosen(''); setName(''); setModel(''); setBinding(''); onClose(); }}
      onSubmit={async () => {
        const solution = await create.mutateAsync({ template: chosen, name: name.trim(), mapping: mappingOf(template, model, binding) });
        void navigate(`/w/${workspace}/solutions/${solution.slug}`);
      }}>
      <Field label={t('solutions.template')} required>
        <RadioGroup value={chosen} className={styles.templates} onChange={(_, d) => {
          setChosen(d.value);
          if (name === '' || templates.some((tpl) => tpl.name === name)) setName(templates.find((tpl) => tpl.id === d.value)?.name ?? '');
        }}>
          {templates.map((tpl) => <Radio key={tpl.id} value={tpl.id} label={`${tpl.name} — ${tpl.description}`} />)}
        </RadioGroup>
      </Field>
      {own.length > 0 && (
        <ul className={styles.ownTemplates} aria-label={t('solutions.ownTemplates')}>
          {own.map((tpl) => <li key={tpl.id} className={styles.ownTemplate}><Text>{tpl.name}</Text><RemoveTemplateButton template={tpl} onRemove={setRemoving} /></li>)}
        </ul>
      )}
      <RemoveTemplateDialog workspace={workspace} template={removing} onClose={() => setRemoving(null)}
        onRemoved={(tpl) => { if (chosen === tpl.id) setChosen(''); }} />
      <Field label={t('solutions.name')} required><Input value={name} onChange={(_, d) => setName(d.value)} /></Field>
      <TemplateShortForm workspace={workspace} template={template} model={model} binding={binding} onModel={setModel} onBinding={setBinding} />
    </FormDialog>
  );
}

function readAsBase64(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result).replace(/^data:[^,]*,/, ''));
    reader.onerror = () => reject(reader.error ?? new Error('The file could not be read.'));
    reader.readAsDataURL(file);
  });
}

export function ImportDialog({ workspace, open, onClose }: { workspace: string; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const client = useQueryClient();
  const notify = useNotify();
  const [file, setFile] = useState<File | null>(null);
  const importing = useMutation({
    mutationFn: async (chosen: File) => {
      const blob = await readAsBase64(chosen);
      return (await api.POST('/api/v1/workspaces/{workspace}/solutions:import', { params: { path: { workspace } }, body: { blob } })).data!;
    },
  });
  return (
    <FormDialog open={open} title={t('solutions.importTitle')} submitLabel={t('solutions.import')} submitDisabled={file === null || importing.isPending}
      onClose={() => { setFile(null); onClose(); }}
      onSubmit={async () => {
        if (!file) return false;
        const operation = await importing.mutateAsync(file);
        await client.invalidateQueries({ queryKey: areaKey(workspace, 'solutions') });
        const slug = (operation.result as { solution?: string } | undefined)?.solution;
        notify.success(t('solutions.imported', { name: file.name }));
        if (slug) void navigate(`/w/${workspace}/solutions/${slug}`);
        return true;
      }}>
      <Text>{t('solutions.importIntro')}</Text>
      <DropZone accept={packageTypes} maxBytes={packageLimit} onFiles={(files) => setFile(files[0] ?? null)}
        describe={() => t('solutions.dropToImport')} browseLabel={t('solutions.choosePackage')} />
      {file && <Text weight="semibold" role="status">{t('solutions.chosen', { name: file.name })}</Text>}
    </FormDialog>
  );
}

export default function SolutionsList() {
  const { t } = useTranslation();
  const styles = useStyles();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canBuild = atLeast(workspace.role, 'builder');
  const solutions = useSolutions(ws);
  const { designs } = useAllDesigns(ws, solutions.data?.items);
  const [query, setQuery] = useUrlState('q');
  const [view, setView] = useUrlState('view', 'cards');
  const [dialog, setDialog] = useState<'new' | 'template' | 'import' | null>(null);
  const skeleton = useDelayed(solutions.isPending);

  const all: Solution[] = solutions.data?.items ?? [];
  // A list's search keeps what contains the words; the palette's looser letters-in-order matching would keep too much here.
  const shown = query === '' ? all : all.filter((s) => (matchScore(query, s.name, s.description ?? '') ?? 0) >= 60);
  const designsOf = (s: Solution) => designs.filter((d) => d.solution === s.id);

  const columns: DataColumn<Solution>[] = [
    { id: 'name', header: t('solutions.name'), sortValue: (s) => s.name, cell: (s) => <RouterLink to={s.slug} className={styles.link}>{s.name}</RouterLink> },
    { id: 'designs', header: t('solutions.designs'), cell: (s) => <KindCounts designs={designsOf(s)} /> },
    { id: 'apps', header: t('solutions.apps'), align: 'end', sortValue: (s) => s.apps, cell: (s) => s.apps },
    { id: 'updated', header: t('solutions.updated'), sortValue: (s) => s.updatedAt, cell: (s) => formatRelative(s.updatedAt) },
  ];

  const actions = canBuild ? {
    primary: <Button appearance="primary" icon={<AddRegular />} onClick={() => setDialog('new')}>{t('solutions.new')}</Button>,
    secondary: <Button icon={<SparkleRegular />} onClick={() => setDialog('template')}>{t('solutions.fromTemplate')}</Button>,
    more: [{ id: 'import', label: t('solutions.import'), icon: <ArrowImportRegular />, onSelect: () => setDialog('import') }],
  } : {};

  let body;
  if (solutions.isError) body = <ErrorState error={solutions.error} onRetry={() => void solutions.refetch()} />;
  else if (solutions.isPending) body = skeleton ? <SkeletonRows label={t('solutions.loading')} /> : null;
  else if (all.length === 0) {
    body = (
      <EmptyState icon={WrenchRegular} title={t('area.solutions.firstUse')} body={t('area.solutions.intro')}
        action={canBuild ? <>
          <Button appearance="primary" onClick={() => setDialog('new')}>{t('solutions.new')}</Button>
          <Button onClick={() => setDialog('template')}>{t('solutions.fromTemplate')}</Button>
        </> : undefined} />
    );
  } else if (view === 'list') {
    body = <DataTable label={t('solutions.title')} columns={columns} rows={shown} getRowId={(s) => s.id} persistKey="solutions" empty={null}
      filtered={query !== ''} onClearFilters={() => setQuery('')} rowLabel={(s) => s.name} />;
  } else if (shown.length === 0) {
    body = <EmptyState title={t('table.noMatches')} action={<Button onClick={() => setQuery('')}>{t('filter.clear')}</Button>} />;
  } else {
    body = (
      <ul className={styles.cards} aria-label={t('solutions.title')}>
        {shown.map((s) => (
          <li key={s.id}>
            <Card className={styles.card}>
              <RouterLink to={s.slug} className={styles.link}><Text weight="semibold" size={400}>{s.name}</Text></RouterLink>
              {s.description && <Text className={styles.muted}>{s.description}</Text>}
              <KindCounts designs={designsOf(s)} />
              <Text size={200} className={styles.muted}>{t('solutions.changed', { when: formatRelative(s.updatedAt), name: s.updatedBy?.name ?? '' })}</Text>
            </Card>
          </li>
        ))}
      </ul>
    );
  }

  return (
    <Page title={t('area.solutions.title')} {...actions}>
      {all.length > 0 && (
        <div className={styles.toolbar}>
          <FilterBar search={query} onSearch={setQuery} searchLabel={t('solutions.search')} onClear={() => setQuery('')} />
          <div className={styles.views} role="group" aria-label={t('solutions.view')}>
            <Tooltip content={t('solutions.cards')} relationship="label">
              <ToggleButton appearance="subtle" icon={<GridRegular />} checked={view !== 'list'} onClick={() => setView('cards')} />
            </Tooltip>
            <Tooltip content={t('solutions.list')} relationship="label">
              <ToggleButton appearance="subtle" icon={<TextBulletListLtrRegular />} checked={view === 'list'} onClick={() => setView('list')} />
            </Tooltip>
          </div>
        </div>
      )}
      {body}
      <NewSolutionDialog workspace={ws} open={dialog === 'new'} onClose={() => setDialog(null)} />
      <TemplateDialog workspace={ws} open={dialog === 'template'} onClose={() => setDialog(null)} />
      <ImportDialog workspace={ws} open={dialog === 'import'} onClose={() => setDialog(null)} />
    </Page>
  );
}
