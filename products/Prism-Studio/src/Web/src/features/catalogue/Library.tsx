// Skills and prompts (design 12, section 6.9; STU-CAT-7, STU-CAT-10): a skill imported by dropping or choosing its folder's archive, its
// files as a tree, and its versions with what each changed (its own page, SkillPage.tsx, shows a file, a difference, and the deletes); a
// prompt's versions, each read with its findings and taken back into the text, with their difference, its variables, and Draft and Improve,
// which show a suggestion to accept, edit or discard: nothing is saved until a version is saved.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { DocumentRegular, FolderRegular, SparkleRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink } from 'react-router';
import { api, upload } from '@/api/client';
import { key } from '@/api/keys';
import type { components } from '@/api/schema.gen';
import { formatRelative } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { DropZone } from '@/ui/DropZone';
import { Button, Caption1, Card, Field, Input, makeStyles, MessageBar, MessageBarActions, MessageBarBody, Select, Subtitle2, Text, Textarea, tokens } from '@/ui/primitives';
import { EmptyState, ErrorState, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(340px, 1fr))', alignItems: 'start' },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  tree: { listStyleType: 'none', margin: 0, paddingInlineStart: tokens.spacingHorizontalL },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXS },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap' },
  grow: { flexGrow: 1 },
  muted: { color: tokens.colorNeutralForeground3 },
  added: { backgroundColor: tokens.colorPaletteGreenBackground1 },
  removed: { backgroundColor: tokens.colorPaletteRedBackground1, textDecorationLine: 'line-through' },
  text: { margin: 0, padding: tokens.spacingHorizontalS, fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200, whiteSpace: 'pre-wrap', backgroundColor: tokens.colorNeutralBackground3, borderRadius: tokens.borderRadiusMedium },
  diff: { margin: 0, padding: tokens.spacingHorizontalS, fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200, listStyleType: 'none', display: 'grid', gap: '1px' },
});

/** A skill as Studio serves it (T8.4). */
type Skill = components['schemas']['SkillView'];

interface TreeNode { name: string; path: string; children: TreeNode[] }

/** Paths as a tree of folders and files, folders first. */
export function treeOf(paths: readonly string[]): TreeNode[] {
  const root: TreeNode = { name: '', path: '', children: [] };
  for (const path of paths) {
    let node = root;
    path.split('/').forEach((part, i, parts) => {
      let next = node.children.find((c) => c.name === part);
      if (!next) { next = { name: part, path: parts.slice(0, i + 1).join('/'), children: [] }; node.children.push(next); }
      node = next;
    });
  }
  const sort = (n: TreeNode): TreeNode => ({ ...n, children: n.children.map(sort).sort((a, b) => (Number(b.children.length > 0) - Number(a.children.length > 0)) || a.name.localeCompare(b.name)) });
  return sort(root).children;
}

/** Files as nested lists: a folder's name, then the list of what it holds. */
function Tree({ nodes, label }: { nodes: TreeNode[]; label: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  return (
    <ul className={styles.tree} aria-label={label}>
      {nodes.map((n) => (
        <li key={n.path}>
          {n.children.length > 0 ? <FolderRegular aria-hidden /> : <DocumentRegular aria-hidden />} {n.name}
          {n.children.length > 0 && <Tree nodes={n.children} label={t('catalogue.skills.inFolder', { name: n.name })} />}
        </li>
      ))}
    </ul>
  );
}

function SkillCard({ skill, ws }: { skill: Skill; ws: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const versions = useQuery({
    queryKey: key(ws, 'skills', skill.slug, 'versions'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/skills/{skill}/versions', { signal, params: { path: { workspace: ws, skill: skill.slug } } })).data!,
  });
  return (
    <Card className={styles.card} role="region" aria-label={skill.name}>
      <Subtitle2 as="h2"><RouterLink to={`/w/${ws}/catalogue/skills/${encodeURIComponent(skill.slug)}`}>{skill.name}</RouterLink></Subtitle2>
      <Caption1>{t('catalogue.skills.version', { version: skill.latestVersion })}</Caption1>
      <Tree nodes={treeOf(skill.files)} label={t('catalogue.skills.files', { name: skill.name })} />
      <Text weight="semibold">{t('catalogue.skills.versions')}</Text>
      {versions.isPending ? <SkeletonRows rows={2} label={t('app.loading')} /> : (
        <ul className={styles.list} aria-label={t('catalogue.skills.versionsOf', { name: skill.name })}>
          {(versions.data?.items ?? []).map((v) => (
            <li key={v.number}>
              <Text>{t('catalogue.skills.versionLine', { version: v.number, name: v.createdBy, when: formatRelative(v.createdAt) })}</Text>
              {v.changes && (
                <Caption1 block className={styles.muted}>
                  {[...v.changes.added.map((f) => t('catalogue.skills.added', { file: f })), ...v.changes.changed.map((f) => t('catalogue.skills.changed', { file: f })), ...v.changes.removed.map((f) => t('catalogue.skills.removed', { file: f }))].join(' · ')}
                </Caption1>
              )}
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}

export function Skills() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canChange = atLeast(workspace.role, 'admin');
  const skills = useQuery({
    queryKey: key(ws, 'skills', 'list'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/skills', { signal, params: { path: { workspace: ws } } })).data!,
  });
  const [progress, setProgress] = useState<number | null>(null);
  const importSkill = async (file: File) => {
    setProgress(0);
    try {
      const skill = await upload<Skill>(`/api/v1/workspaces/${encodeURIComponent(ws)}/skills:import`, file, setProgress);
      void client.invalidateQueries({ queryKey: key(ws, 'skills') });
      notify.success(t('catalogue.skills.imported', { name: skill.name }));
    } catch (error) {
      notify.error(error);
    } finally {
      setProgress(null);
    }
  };
  return (
    <div className={styles.card}>
      {canChange && (
        <DropZone accept={['.zip', '.tar', '.gz', 'application/zip']} maxBytes={20 * 1024 * 1024} describe={(n) => t('catalogue.skills.drop', { count: n })}
          browseLabel={t('catalogue.skills.choose')} disabled={progress !== null} onFiles={(files) => { if (files[0]) void importSkill(files[0]); }} />
      )}
      {progress !== null && <Caption1 role="status">{t('catalogue.skills.importing', { percent: Math.round(progress * 100) })}</Caption1>}
      {skills.isPending ? <SkeletonRows rows={2} label={t('app.loading')} /> : skills.error ? <ErrorState error={skills.error} /> : (skills.data?.items ?? []).length === 0
        ? <EmptyState title={t('catalogue.skills.none')} compact />
        : <div className={styles.grid}>{skills.data!.items.map((s) => <SkillCard key={s.id} skill={s} ws={ws} />)}</div>}
    </div>
  );
}

/** The variables a prompt's text names: `{{name}}`. */
export function variablesOf(text: string): string[] {
  return [...new Set([...text.matchAll(/\{\{\s*([A-Za-z_][A-Za-z0-9_.]*)\s*\}\}/g)].map((m) => m[1]!))];
}

function PromptCard({ prompt, ws, canChange }: { prompt: { slug: string; name: string; latestVersion: number | string; description?: string | null; latest?: { text: string; variables: string[] } | null }; ws: string; canChange: boolean }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const latest = Number(prompt.latestVersion);
  const [text, setText] = useState(prompt.latest?.text ?? '');
  const [goal, setGoal] = useState('');
  const [suggestion, setSuggestion] = useState<string | null>(null);
  const [from, setFrom] = useState(String(Math.max(1, latest - 1)));
  const diff = useQuery({
    queryKey: key(ws, 'prompts', prompt.slug, 'diff', from, latest),
    enabled: latest > 1,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/prompts/{slug}/diff', { signal, params: { path: { workspace: ws, slug: prompt.slug }, query: { from: Number(from), to: latest } } })).data!,
  });
  const assist = useMutation({
    mutationFn: async (kind: 'draft' | 'improve') => {
      const body = { goal: goal.trim() || null, text };
      const r = kind === 'draft'
        ? await api.POST('/api/v1/workspaces/{workspace}/prompts:draft', { params: { path: { workspace: ws } }, body })
        : await api.POST('/api/v1/workspaces/{workspace}/prompts:improve', { params: { path: { workspace: ws } }, body });
      return r.data!.text;
    },
    onSuccess: setSuggestion,
  });
  const saveVersion = useMutation({
    mutationFn: async () => (await api.POST('/api/v1/workspaces/{workspace}/prompts/{slug}/versions', { params: { path: { workspace: ws, slug: prompt.slug } }, body: { text, variables: variablesOf(text) } })).data!,
    onSuccess: (v) => { void client.invalidateQueries({ queryKey: key(ws, 'prompts') }); notify.success(t('catalogue.prompts.saved', { version: v.number })); },
  });
  // The latest version until another is picked.
  const [picked, setPicked] = useState<string | null>(null);
  const shown = picked ?? String(latest);
  const version = useQuery({
    queryKey: key(ws, 'prompts', prompt.slug, 'version', shown),
    enabled: latest > 0,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/prompts/{slug}/versions/{number}', { signal, params: { path: { workspace: ws, slug: prompt.slug, number: Number(shown) } } })).data!,
  });
  const variables = variablesOf(text);
  return (
    <Card className={styles.card} role="region" aria-label={prompt.name}>
      <Subtitle2 as="h2">{prompt.name}</Subtitle2>
      {prompt.description && <Caption1>{prompt.description}</Caption1>}
      <Field label={t('catalogue.prompts.text')}>
        <Textarea value={text} rows={5} disabled={!canChange} onChange={(_, d) => setText(d.value)} />
      </Field>
      <Caption1>{variables.length > 0 ? t('catalogue.prompts.variables', { names: variables.join(', ') }) : t('catalogue.prompts.noVariables')}</Caption1>
      {canChange && (
        <>
          <div className={styles.row}>
            <Field label={t('catalogue.prompts.goal')} className={styles.grow}><Input value={goal} onChange={(_, d) => setGoal(d.value)} /></Field>
            <Button icon={<SparkleRegular />} disabled={assist.isPending || goal.trim() === ''} onClick={() => assist.mutate('draft')}>{t('catalogue.prompts.draft')}</Button>
            <Button icon={<SparkleRegular />} disabled={assist.isPending || text.trim() === ''} onClick={() => assist.mutate('improve')}>{t('catalogue.prompts.improve')}</Button>
          </div>
          {suggestion !== null && (
            <MessageBar intent="info" layout="multiline">
              <MessageBarBody><Text weight="semibold">{t('catalogue.prompts.suggestion')}</Text><Text block>{suggestion}</Text></MessageBarBody>
              <MessageBarActions>
                <Button onClick={() => { setText(suggestion); setSuggestion(null); }}>{t('catalogue.prompts.accept')}</Button>
                <Button onClick={() => setSuggestion(null)}>{t('catalogue.prompts.discard')}</Button>
              </MessageBarActions>
            </MessageBar>
          )}
          {assist.error && <ErrorState error={assist.error} compact />}
          <span><Button appearance="primary" disabled={saveVersion.isPending || text === (prompt.latest?.text ?? '')} onClick={() => saveVersion.mutate()}>{t('catalogue.prompts.saveVersion')}</Button></span>
        </>
      )}
      {latest > 0 && (
        <section aria-label={t('catalogue.prompts.versions')} className={styles.card}>
          <div className={styles.row}>
            <Text weight="semibold" className={styles.grow}>{t('catalogue.prompts.versions')}</Text>
            <Select aria-label={t('catalogue.prompts.showVersion')} value={shown} onChange={(_, d) => setPicked(d.value)}>
              {Array.from({ length: latest }, (_, i) => latest - i).map((n) => <option key={n} value={n}>{t('catalogue.prompts.versionN', { version: n })}</option>)}
            </Select>
          </div>
          {version.isPending ? <SkeletonRows rows={2} label={t('app.loading')} /> : version.error ? <ErrorState error={version.error} compact onRetry={() => void version.refetch()} /> : (
            <>
              <Caption1 className={styles.muted}>{t('catalogue.prompts.versionBy', { version: version.data.number, name: version.data.createdBy, when: formatRelative(version.data.createdAt) })}</Caption1>
              <pre className={styles.text} aria-label={t('catalogue.prompts.textOf', { version: version.data.number })}>{version.data.text}</pre>
              {(version.data.findings ?? []).length > 0 && (
                <ul className={styles.list} aria-label={t('catalogue.prompts.findings')}>
                  {(version.data.findings ?? []).map((f, i) => (
                    <li key={i}><Caption1>{f.code === 'prompt.variable_unused' ? t('catalogue.prompts.finding.unused', { variable: f.arguments?.variable ?? '' }) : f.code === 'prompt.variable_undeclared' ? t('catalogue.prompts.finding.undeclared', { variable: f.arguments?.variable ?? '' }) : f.code}</Caption1></li>
                  ))}
                </ul>
              )}
              {canChange && version.data.text !== text && <span><Button size="small" onClick={() => setText(version.data.text)}>{t('catalogue.prompts.useText')}</Button></span>}
            </>
          )}
        </section>
      )}
      {latest > 1 && (
        <section aria-label={t('catalogue.prompts.difference')}>
          <div className={styles.row}>
            <Text weight="semibold" className={styles.grow}>{t('catalogue.prompts.differenceTo', { version: latest })}</Text>
            <Select aria-label={t('catalogue.prompts.from')} value={from} onChange={(_, d) => setFrom(d.value)}>
              {Array.from({ length: latest - 1 }, (_, i) => i + 1).map((n) => <option key={n} value={n}>{t('catalogue.prompts.versionN', { version: n })}</option>)}
            </Select>
          </div>
          <ul className={styles.diff}>
            {(diff.data ?? []).map((line, i) => <li key={i} className={line.kind === 'added' ? styles.added : line.kind === 'removed' ? styles.removed : undefined}>{line.kind === 'added' ? '+ ' : line.kind === 'removed' ? '− ' : '  '}{line.text}</li>)}
          </ul>
        </section>
      )}
    </Card>
  );
}

export function Prompts() {
  const { t } = useTranslation();
  const styles = useStyles();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const prompts = useQuery({
    queryKey: key(ws, 'prompts', 'list'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/prompts', { signal, params: { path: { workspace: ws } } })).data!,
  });
  if (prompts.isPending) return <SkeletonRows rows={2} label={t('app.loading')} />;
  if (prompts.error) return <ErrorState error={prompts.error} />;
  if ((prompts.data ?? []).length === 0) return <EmptyState title={t('catalogue.prompts.none')} compact />;
  return <div className={styles.grid}>{prompts.data!.map((p) => <PromptCard key={p.id} prompt={p} ws={ws} canChange={atLeast(workspace.role, 'builder')} />)}</div>;
}
