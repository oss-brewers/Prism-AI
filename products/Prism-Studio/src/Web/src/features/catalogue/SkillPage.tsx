// A skill's page (design 12, section 6.9; STU-CAT-7): its versions, each with what it changed; a version's files as a tree, with the chosen
// file shown; the difference between two versions, by path. An administrator edits a text file and saves the change as a new version (the
// server imports the edited files as any other; the same files as a version it has is that version, not a new one), deletes a version, and
// deletes the skill. A version that a live or latest design version pins is not taken from under it: the server refuses and names the pins.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowLeftRegular, DeleteRegular, DocumentRegular, EditRegular, FolderRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, useNavigate, useParams, useSearchParams } from 'react-router';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { isApiError } from '@/api/problems';
import type { components } from '@/api/schema.gen';
import { formatBytes, formatRelative } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { CodeBlock } from '@/ui/CodeBlock';
import { ConfirmDialog } from '@/ui/Dialogs';
import {
  Badge, Button, Caption1, Card, Field, makeStyles, MessageBar, MessageBarBody, Select, Subtitle2, Text, Textarea, tokens, Tooltip,
} from '@/ui/primitives';
import { EmptyState, ErrorState, SkeletonBlock, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { treeOf } from './Library';

const useStyles = makeStyles({
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(340px, 1fr))', alignItems: 'start' },
  card: { display: 'grid', gap: tokens.spacingVerticalS, minWidth: 0 },
  head: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap' },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  tree: { listStyleType: 'none', margin: 0, paddingInlineStart: tokens.spacingHorizontalL },
  muted: { color: tokens.colorNeutralForeground3 },
  back: { display: 'inline-flex', gap: tokens.spacingHorizontalXS, alignItems: 'center', marginBlockEnd: tokens.spacingVerticalM },
  wide: { gridColumn: '1 / -1' },
  mono: { fontFamily: tokens.fontFamilyMonospace },
  facts: { margin: 0, display: 'grid', gridTemplateColumns: 'max-content 1fr', columnGap: tokens.spacingHorizontalM, rowGap: tokens.spacingVerticalXXS },
  fact: { margin: 0 },
});

type Skill = components['schemas']['SkillView'];
type SkillVersion = components['schemas']['SkillVersionView'];
interface TreeNode { name: string; path: string; children: TreeNode[] }

/** Whether a file of this media type is shown as text (the server's types by extension: SkillImporter.MediaTypes). */
export function isTextFile(mediaType: string | undefined): boolean {
  return mediaType !== undefined && (mediaType.startsWith('text/') || ['application/json', 'application/yaml', 'application/xml'].includes(mediaType));
}

const languageByExtension: Readonly<Record<string, string>> = { md: 'markdown', py: 'python', js: 'javascript', mjs: 'javascript', json: 'json', yaml: 'yaml', yml: 'yaml', sh: 'bash', html: 'html', xml: 'xml' };
const languageOf = (path: string) => languageByExtension[path.split('.').pop()?.toLowerCase() ?? ''] ?? '';

// The file's path is one catch-all parameter ({**path}): its slashes stay slashes, each segment encoded on its own.
const filePath = (pathname: string, params: Record<string, unknown>) =>
  pathname.replace(/\{([^}]+)\}/g, (_, name: string) => (name === 'path' ? String(params.path).split('/').map(encodeURIComponent).join('/') : encodeURIComponent(String(params[name]))));

/** A version's files as nested lists, each file a button that shows it. */
function FileTree({ nodes, label, chosen, onChoose }: { nodes: TreeNode[]; label: string; chosen: string | null; onChoose: (path: string) => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  return (
    <ul className={styles.tree} aria-label={label}>
      {nodes.map((n) => (
        <li key={n.path}>
          {n.children.length > 0 ? (
            <><FolderRegular aria-hidden /> {n.name}<FileTree nodes={n.children} label={t('catalogue.skills.inFolder', { name: n.name })} chosen={chosen} onChoose={onChoose} /></>
          ) : (
            <Button appearance="transparent" size="small" icon={<DocumentRegular />} aria-current={chosen === n.path ? 'true' : undefined}
              style={chosen === n.path ? { fontWeight: tokens.fontWeightSemibold } : undefined} onClick={() => onChoose(n.path)}>{n.name}</Button>
          )}
        </li>
      ))}
    </ul>
  );
}

/** The chosen file of a version: its text, or why it is not shown; an administrator edits it into a new version, or removes it from one. */
function FileView({ ws, skill, version, path, canChange, onSaved }: {
  ws: string; skill: Skill; version: SkillVersion; path: string; canChange: boolean; onSaved: (number: number, path: string | null) => void;
}) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const number = Number(version.number);
  const entry = version.entries?.find((e) => e.path === path);
  const text = isTextFile(entry?.mediaType ?? (path.endsWith('.md') ? 'text/markdown' : undefined));
  const [editing, setEditing] = useState<string | null>(null);
  const file = useQuery({
    queryKey: key(ws, 'skills', skill.slug, 'file', number, path),
    enabled: text,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/skills/{skill}/versions/{number}/files/{path}', {
      signal, params: { path: { workspace: ws, skill: skill.slug, number, path } }, parseAs: 'text', pathSerializer: filePath,
    })).data as unknown as string,
  });
  const save = useMutation({
    mutationFn: async (change: { text: string } | { remove: true }) => {
      const answer = await api.POST('/api/v1/workspaces/{workspace}/skills/{skill}/versions', {
        params: { path: { workspace: ws, skill: skill.slug } }, body: { basedOn: number, files: [{ path, ...change }] },
      });
      return { skill: answer.data!, created: answer.response.status === 201 };
    },
    onSuccess: ({ skill: saved, created }, change) => {
      void client.invalidateQueries({ queryKey: key(ws, 'skills') });
      setEditing(null);
      if (created) notify.success(t('catalogue.skillPage.savedVersion', { version: String(saved.latestVersion) }));
      else notify.success(t('catalogue.skillPage.sameAsVersion'));
      onSaved(Number(saved.latestVersion), 'remove' in change ? null : path);
    },
  });
  const isSkillFile = path === 'SKILL.md';
  return (
    <Card className={`${styles.card} ${styles.wide}`} role="region" aria-label={t('catalogue.skillPage.fileOf', { path })}>
      <div className={styles.head}>
        <Subtitle2 as="h2" className={styles.mono}>{path}</Subtitle2>
        {entry && <Caption1 className={styles.muted}>{t('catalogue.skillPage.fileLine', { role: t(`catalogue.skillPage.role.${['skill', 'script'].includes(entry.role) ? entry.role as 'skill' | 'script' : 'resource'}`), size: formatBytes(Number(entry.sizeBytes)) })}</Caption1>}
      </div>
      {!text ? <Text>{t('catalogue.skillPage.notText', { type: entry?.mediaType ?? '' })}</Text>
        : file.isPending ? <SkeletonBlock lines={4} label={t('app.loading')} />
          : file.error ? <ErrorState error={file.error} compact onRetry={() => void file.refetch()} />
            : editing !== null ? (
              <>
                <Field label={t('catalogue.skillPage.editText', { path })}>
                  <Textarea value={editing} rows={14} className={styles.mono} onChange={(_, d) => setEditing(d.value)} />
                </Field>
                <Caption1 className={styles.muted}>{t('catalogue.skillPage.editHint', { version: String(number) })}</Caption1>
                <div className={styles.row}>
                  <Button appearance="primary" disabled={save.isPending || editing === file.data} onClick={() => save.mutate({ text: editing })}>{t('catalogue.skillPage.saveVersion')}</Button>
                  <Button disabled={save.isPending} onClick={() => { setEditing(null); save.reset(); }}>{t('catalogue.skillPage.cancel')}</Button>
                </div>
              </>
            ) : <CodeBlock code={file.data ?? ''} language={languageOf(path)} />}
      {save.error && <ErrorState error={save.error} compact />}
      {canChange && editing === null && (
        <div className={styles.row}>
          {text && file.data !== undefined && <Button icon={<EditRegular />} onClick={() => setEditing(file.data ?? '')}>{t('catalogue.skillPage.edit')}</Button>}
          {!isSkillFile && <Button appearance="subtle" icon={<DeleteRegular />} disabled={save.isPending} onClick={() => save.mutate({ remove: true })}>{t('catalogue.skillPage.removeFile')}</Button>}
        </div>
      )}
    </Card>
  );
}

function Difference({ ws, skill, numbers }: { ws: string; skill: Skill; numbers: readonly number[] }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const latest = numbers[0]!;
  const [to, setTo] = useState(String(latest));
  const [from, setFrom] = useState(String(numbers[1] ?? latest));
  const diff = useQuery({
    queryKey: key(ws, 'skills', skill.slug, 'diff', from, to),
    enabled: from !== to,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/skills/{skill}/diff', {
      signal, params: { path: { workspace: ws, skill: skill.slug }, query: { from: Number(from), to: Number(to) } },
    })).data!,
  });
  const options = numbers.map((n) => <option key={n} value={n}>{t('catalogue.prompts.versionN', { version: n })}</option>);
  const groups = diff.data ? ([['added', diff.data.added], ['changed', diff.data.changed], ['removed', diff.data.removed]] as const) : [];
  return (
    <Card className={styles.card} role="region" aria-label={t('catalogue.skillPage.difference')}>
      <Subtitle2 as="h2">{t('catalogue.skillPage.difference')}</Subtitle2>
      <div className={styles.row}>
        <Field label={t('catalogue.skillPage.from')}><Select value={from} onChange={(_, d) => setFrom(d.value)}>{options}</Select></Field>
        <Field label={t('catalogue.skillPage.to')}><Select value={to} onChange={(_, d) => setTo(d.value)}>{options}</Select></Field>
      </div>
      {from === to ? <Caption1 className={styles.muted}>{t('catalogue.skillPage.sameVersion')}</Caption1>
        : diff.isPending ? <SkeletonRows rows={2} label={t('app.loading')} />
          : diff.error ? <ErrorState error={diff.error} compact onRetry={() => void diff.refetch()} />
            : groups.every(([, files]) => files.length === 0) ? <Caption1>{t('catalogue.skillPage.noDifference')}</Caption1> : (
              <ul className={styles.list} aria-label={t('catalogue.skillPage.changesFromTo', { from, to })}>
                {groups.flatMap(([kind, files]) => files.map((f) => <li key={`${kind}:${f}`}><Text className={styles.mono}>{t(`catalogue.skills.${kind}`, { file: f })}</Text></li>))}
              </ul>
            )}
    </Card>
  );
}

export function SkillPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const navigate = useNavigate();
  const { skill: slug = '' } = useParams();
  const [search, setSearch] = useSearchParams();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  // Saving, deleting and importing skills is the catalogue's administration (ManageCatalogue); every member reads them.
  const canChange = atLeast(workspace.role, 'admin');
  const [deleting, setDeleting] = useState<{ version: number | null } | null>(null);
  const [pinnedBy, setPinnedBy] = useState<string | null>(null);
  const skill = useQuery({
    queryKey: key(ws, 'skills', 'item', slug),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/skills/{skill}', { signal, params: { path: { workspace: ws, skill: slug } } })).data!,
  });
  const versions = useQuery({
    queryKey: key(ws, 'skills', slug, 'versions'),
    enabled: skill.isSuccess,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/skills/{skill}/versions', { signal, params: { path: { workspace: ws, skill: slug } } })).data!,
  });
  const latest = Number(skill.data?.latestVersion ?? 0);
  const chosenNumber = Number(search.get('version')) || latest;
  const chosenFile = search.get('file');
  const version = useQuery({
    queryKey: key(ws, 'skills', slug, 'version', chosenNumber),
    enabled: skill.isSuccess && chosenNumber > 0,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/skills/{skill}/versions/{number}', { signal, params: { path: { workspace: ws, skill: slug, number: chosenNumber } } })).data!,
  });
  const choose = (next: { version?: number; file?: string | null }) => {
    const params = new URLSearchParams(search);
    if (next.version !== undefined) params.set('version', String(next.version));
    if (next.file === null) params.delete('file');
    else if (next.file !== undefined) params.set('file', next.file);
    setSearch(params, { replace: true });
  };

  const back = <RouterLink className={styles.back} to={`/w/${ws}/catalogue/skills`}><ArrowLeftRegular aria-hidden />{t('catalogue.skillPage.back')}</RouterLink>;
  if (skill.isPending) return <SkeletonBlock lines={6} label={t('app.loading')} />;
  if (skill.error) return <div>{back}<ErrorState error={skill.error} onRetry={() => void skill.refetch()} /></div>;
  const it = skill.data;
  const items = versions.data?.items ?? [];
  const numbers = items.map((v) => Number(v.number));
  const onlyVersion = items.length === 1;
  const remove = async () => {
    const target = deleting!.version;
    try {
      if (target === null) await api.DELETE('/api/v1/workspaces/{workspace}/skills/{skill}', { params: { path: { workspace: ws, skill: slug } } });
      else await api.DELETE('/api/v1/workspaces/{workspace}/skills/{skill}/versions/{number}', { params: { path: { workspace: ws, skill: slug, number: target } } });
    } catch (error) {
      if (isApiError(error, 'studio.catalogue.in_use')) setPinnedBy((error.problem.details?.versions ?? '').split(',').filter(Boolean).join(', ') || (error.problem.detail ?? ''));
      throw error;
    }
    // Deleting a skill's only version deletes the skill.
    if (target === null || onlyVersion) {
      client.removeQueries({ queryKey: key(ws, 'skills', 'item', slug) });
      void client.invalidateQueries({ queryKey: key(ws, 'skills', 'list') });
      notify.success(t('catalogue.skillPage.deletedSkill', { name: it.name }));
      void navigate(`/w/${ws}/catalogue/skills`);
      return;
    }
    void client.invalidateQueries({ queryKey: key(ws, 'skills') });
    if (target === chosenNumber) choose({ version: numbers.find((n) => n !== target) ?? latest, file: null });
    notify.success(t('catalogue.skillPage.deletedVersion', { version: String(target) }));
  };
  const v = version.data;
  const front = v?.frontMatter;
  return (
    <div>
      {back}
      <div className={styles.grid}>
        <Card className={styles.card} role="region" aria-label={it.name}>
          <div className={styles.head}>
            <Subtitle2 as="h2">{it.name}</Subtitle2>
            {it.hasScripts && <Badge appearance="tint" color="warning">{t('catalogue.skillPage.hasScripts')}</Badge>}
          </div>
          {it.description && <Text>{it.description}</Text>}
          <Caption1 className={styles.muted}>
            {t('catalogue.skills.version', { version: it.latestVersion })}{it.updatedAt ? ` · ${t('catalogue.toolPage.changed', { when: formatRelative(it.updatedAt) })}` : ''}
          </Caption1>
          {canChange && <span><Button appearance="subtle" icon={<DeleteRegular />} onClick={() => { setPinnedBy(null); setDeleting({ version: null }); }}>{t('catalogue.skillPage.deleteSkill')}</Button></span>}
        </Card>
        <Card className={styles.card} role="region" aria-label={t('catalogue.skills.versionsOf', { name: it.name })}>
          <Subtitle2 as="h2">{t('catalogue.skills.versions')}</Subtitle2>
          {versions.isPending ? <SkeletonRows rows={2} label={t('app.loading')} /> : versions.error ? <ErrorState error={versions.error} compact onRetry={() => void versions.refetch()} /> : (
            <ul className={styles.list} aria-label={t('catalogue.skills.versions')}>
              {items.map((row) => {
                const n = Number(row.number);
                return (
                  <li key={n} className={styles.head}>
                    <span>
                      <Button appearance="transparent" size="small" aria-current={n === chosenNumber ? 'true' : undefined} style={n === chosenNumber ? { fontWeight: tokens.fontWeightSemibold } : undefined}
                        onClick={() => choose({ version: n, file: null })}>{t('catalogue.prompts.versionN', { version: n })}</Button>
                      <Caption1 className={styles.muted}>{t('catalogue.skillPage.byWhen', { name: row.createdBy, when: formatRelative(row.createdAt) })}</Caption1>
                      {row.changes && (
                        <Caption1 block className={styles.muted}>
                          {[...row.changes.added.map((f) => t('catalogue.skills.added', { file: f })), ...row.changes.changed.map((f) => t('catalogue.skills.changed', { file: f })), ...row.changes.removed.map((f) => t('catalogue.skills.removed', { file: f }))].join(' · ')}
                        </Caption1>
                      )}
                    </span>
                    {canChange && (
                      <Tooltip content={t('catalogue.skillPage.deleteVersionN', { version: n })} relationship="label">
                        <Button appearance="subtle" size="small" icon={<DeleteRegular />} onClick={() => { setPinnedBy(null); setDeleting({ version: n }); }} />
                      </Tooltip>
                    )}
                  </li>
                );
              })}
            </ul>
          )}
        </Card>
        <Card className={styles.card} role="region" aria-label={t('catalogue.skillPage.filesOfVersion', { version: chosenNumber })}>
          <Subtitle2 as="h2">{t('catalogue.skillPage.filesOfVersion', { version: chosenNumber })}</Subtitle2>
          {version.isPending ? <SkeletonRows rows={3} label={t('app.loading')} /> : version.error ? <ErrorState error={version.error} compact onRetry={() => void version.refetch()} /> : v && (
            <>
              {front && (
                <dl className={styles.facts}>
                  {front.license && <><dt><Caption1>{t('catalogue.skillPage.licence')}</Caption1></dt><dd className={styles.fact}><Caption1>{front.license}</Caption1></dd></>}
                  {front.compatibility && <><dt><Caption1>{t('catalogue.skillPage.compatibility')}</Caption1></dt><dd className={styles.fact}><Caption1>{front.compatibility}</Caption1></dd></>}
                  {front.allowedTools && <><dt><Caption1>{t('catalogue.skillPage.allowedTools')}</Caption1></dt><dd className={styles.fact}><Caption1>{front.allowedTools}</Caption1></dd></>}
                  {v.sizeBytes !== undefined && <><dt><Caption1>{t('catalogue.skillPage.size')}</Caption1></dt><dd className={styles.fact}><Caption1>{formatBytes(Number(v.sizeBytes))}</Caption1></dd></>}
                </dl>
              )}
              {v.files.length === 0 ? <EmptyState title={t('catalogue.skillPage.noFiles')} compact />
                : <FileTree nodes={treeOf(v.files)} label={t('catalogue.skills.files', { name: it.name })} chosen={chosenFile} onChoose={(path) => choose({ file: path })} />}
            </>
          )}
        </Card>
        {numbers.length > 1 && <Difference key={numbers.join(',')} ws={ws} skill={it} numbers={numbers} />}
        {v && chosenFile && v.files.includes(chosenFile) && (
          <FileView key={`${chosenNumber}:${chosenFile}`} ws={ws} skill={it} version={v} path={chosenFile} canChange={canChange}
            onSaved={(number, path) => choose({ version: number, file: path })} />
        )}
      </div>
      <ConfirmDialog open={deleting !== null} danger onClose={() => setDeleting(null)} onConfirm={remove}
        title={deleting?.version == null ? t('catalogue.skillPage.deleteSkillTitle', { name: it.name }) : t('catalogue.skillPage.deleteVersionTitle', { version: deleting.version, name: it.name })}
        confirmLabel={deleting?.version == null ? t('catalogue.skillPage.deleteSkill') : t('catalogue.skillPage.deleteVersion')}>
        <Text>{deleting?.version == null ? t('catalogue.skillPage.deleteSkillBody') : onlyVersion ? t('catalogue.skillPage.deleteOnlyVersionBody') : t('catalogue.skillPage.deleteVersionBody')}</Text>
        {pinnedBy && <MessageBar intent="warning"><MessageBarBody>{t('catalogue.skillPage.pinnedBy', { versions: pinnedBy })}</MessageBarBody></MessageBar>}
      </ConfirmDialog>
    </div>
  );
}
