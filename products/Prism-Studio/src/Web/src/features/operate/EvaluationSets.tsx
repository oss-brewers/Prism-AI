// Evaluation sets set up (T11.5; design 09, section 1.4; design 12, section 6.11): a set made for a design, with the share of cases a run must
// pass and the model grader's quality graders; its page with its cases in the form of PrismAI.Agents.Evaluation (what the user says, the
// conversation before it, tags and what is expected), each added, changed, switched on or off, or deleted, imported from the component's .json
// or .jsonl file after the set's cases or in their place, and exported as that file. Changing a case puts the whole case back (the server
// replaces it), so what the form does not show is sent as it was. A member reads sets and their cases; a builder, who may run tests, changes them.
import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AddRegular, ArrowDownloadRegular, ArrowLeftRegular, ArrowUploadRegular, BeakerRegular, DeleteRegular, DismissRegular, EditRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, useNavigate, useParams } from 'react-router';
import { api } from '@/api/client';
import { asEvaluationCase, asEvaluationSet, evaluationGraders, type EvaluationCase, type EvaluationSet, type EvaluationTurn } from '@/api/evaluation';
import { useDesigns, useSolutions } from '@/api/hooks/solutions';
import { key } from '@/api/keys';
import { isApiError } from '@/api/problems';
import { fieldProblems } from '@/forms/serverErrors';
import { formatDate, formatPercent } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { ConfirmDialog, FormDialog } from '@/ui/Dialogs';
import { DropZone } from '@/ui/DropZone';
import {
  Badge, Button, Caption1, Card, Checkbox, Field, Input, makeStyles, MessageBar, MessageBarBody, Radio, RadioGroup, Select, Subtitle2, Switch, Text, Textarea, tokens,
} from '@/ui/primitives';
import { EmptyState, ErrorState, SkeletonBlock, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { fileNameOf, saveBlob } from './download';
import { ExpectEditor, expectDraft, toExpect, useDescribeExpect, useExpectErrors, type ExpectDraft } from '@/forms/ExpectEditor';

const useStyles = makeStyles({
  back: { display: 'inline-flex', alignItems: 'center', gap: tokens.spacingHorizontalXS, marginBlockEnd: tokens.spacingVerticalM },
  card: { display: 'grid', gap: tokens.spacingVerticalS, marginBlockEnd: tokens.spacingVerticalL },
  head: { display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: tokens.spacingHorizontalS, flexWrap: 'wrap' },
  row: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, flexWrap: 'wrap' },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalM },
  lines: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL },
  grow: { flexGrow: 1, minWidth: 0, overflowWrap: 'anywhere' },
  turn: { display: 'grid', gridTemplateColumns: '140px 1fr auto', gap: tokens.spacingHorizontalS, alignItems: 'end' },
  muted: { color: tokens.colorNeutralForeground3 },
});

const graderKeys = { coherence: 'operate.eval.grader.coherence', fluency: 'operate.eval.grader.fluency', relevance: 'operate.eval.grader.relevance' } as const;
const graderText = (t: (k: (typeof graderKeys)[keyof typeof graderKeys]) => string, g: string) => (g in graderKeys ? t(graderKeys[g as keyof typeof graderKeys]) : g);
const commas = (text: string) => text.split(',').map((s) => s.trim()).filter(Boolean);

/** The share as typed, in per cent, to the share the server takes, 0 to 1; undefined when it is not a share. */
function shareOf(percent: string): number | undefined {
  const n = Number(percent);
  return percent.trim() === '' || !Number.isFinite(n) || n < 0 || n > 100 ? undefined : n / 100;
}

function DesignChoice({ ws, solution, value, onChange }: { ws: string; solution: string; value: string; onChange: (design: string) => void }) {
  const { t } = useTranslation();
  const designs = useDesigns(ws, solution);
  const runnable = (designs.data?.items ?? []).filter((d) => d.kind !== 'context');
  return (
    <Select value={value} disabled={designs.isPending} onChange={(_, d) => onChange(d.value)}>
      <option value="">{designs.isPending ? t('app.loading') : t('operate.eval.form.chooseDesign')}</option>
      {runnable.map((d) => <option key={d.slug} value={d.slug}>{d.name}</option>)}
    </Select>
  );
}

/** Makes a set, or changes a set's name, threshold and graders. */
export function SetDialog({ set, onClose, onSaved }: { set: EvaluationSet | null; onClose: () => void; onSaved: (saved: EvaluationSet) => void }) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const ws = useRequiredWorkspace().slug;
  const solutions = useSolutions(ws);
  const [name, setName] = useState(set?.name ?? '');
  const [solution, setSolution] = useState('');
  const [design, setDesign] = useState('');
  const [percent, setPercent] = useState(String(Math.round((set?.minPassRate ?? 1) * 100)));
  const [graders, setGraders] = useState<string[]>(set?.graders ?? []);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const invalid = (field: string) => (errors[field] ? { validationMessage: errors[field], validationState: 'error' as const } : {});
  const share = shareOf(percent);
  return (
    <FormDialog open title={set ? t('operate.eval.form.editTitle', { name: set.name }) : t('operate.eval.form.newTitle')}
      submitLabel={set ? t('operate.eval.form.save') : t('operate.eval.form.make')}
      submitDisabled={name.trim() === '' || (!set && design === '')} onClose={onClose}
      onSubmit={async () => {
        if (share === undefined) {
          setErrors({ minPassRate: t('operate.eval.form.shareInvalid') });
          return false;
        }
        try {
          const saved = set
            ? (await api.PATCH('/api/v1/workspaces/{workspace}/evaluation-sets/{set}', { params: { path: { workspace: ws, set: set.slug } }, body: { name: name.trim(), minPassRate: share, graders } })).data!
            : (await api.POST('/api/v1/workspaces/{workspace}/evaluation-sets', { params: { path: { workspace: ws } }, body: { name: name.trim(), solution, design, minPassRate: share, graders } })).data!;
          void client.invalidateQueries({ queryKey: key(ws, 'evaluation') });
          onSaved(asEvaluationSet(saved));
          return true;
        } catch (e) {
          const fields: Record<string, string> = { name: 'name', slug: 'name', design: 'design', solution: 'design', minPassRate: 'minPassRate', graders: 'graders' };
          const found = Object.fromEntries(fieldProblems(e).filter((p) => p.field in fields).map((p) => [fields[p.field]!, p.message]));
          if (Object.keys(found).length === 0) throw e;
          setErrors(found);
          return false;
        }
      }}>
      <Field label={t('operate.eval.form.name')} required {...invalid('name')}>
        <Input value={name} onChange={(_, d) => { setName(d.value); setErrors({}); }} />
      </Field>
      {!set && (
        <>
          <Field label={t('operate.eval.form.solution')} required>
            <Select value={solution} disabled={solutions.isPending} onChange={(_, d) => { setSolution(d.value); setDesign(''); setErrors({}); }}>
              <option value="">{t('operate.eval.form.chooseSolution')}</option>
              {(solutions.data?.items ?? []).map((s) => <option key={s.slug} value={s.slug}>{s.name}</option>)}
            </Select>
          </Field>
          <Field label={t('operate.eval.form.design')} hint={t('operate.eval.form.designHint')} required {...invalid('design')}>
            {solution
              ? <DesignChoice ws={ws} solution={solution} value={design} onChange={(d) => { setDesign(d); setErrors({}); }} />
              : <Select disabled value=""><option value="">{t('operate.eval.form.solutionFirst')}</option></Select>}
          </Field>
          {solutions.error && <ErrorState error={solutions.error} compact />}
        </>
      )}
      <Field label={t('operate.eval.form.share')} hint={t('operate.eval.form.shareHint')} required {...invalid('minPassRate')}>
        <Input type="number" min={0} max={100} value={percent} onChange={(_, d) => { setPercent(d.value); setErrors({}); }} contentAfter={<Text>%</Text>} />
      </Field>
      <div role="group" aria-label={t('operate.eval.form.graders')} style={{ display: 'grid' }}>
        <Text weight="semibold">{t('operate.eval.form.graders')}</Text>
        <Caption1>{t('operate.eval.form.gradersHint')}</Caption1>
        {evaluationGraders.map((g) => (
          <Checkbox key={g} label={graderText(t, g)} checked={graders.includes(g)}
            onChange={(_, d) => { setGraders(d.checked === true ? [...graders, g] : graders.filter((x) => x !== g)); setErrors({}); }} />
        ))}
        {errors.graders && <Text role="alert">{errors.graders}</Text>}
      </div>
    </FormDialog>
  );
}

/** A case as the server takes it (`PUT .../cases/{key}` replaces the case): its identifier, what the user says, and the conversation, tags and
 *  expectations it has, each left out only when it has none. */
function caseBody(item: Pick<EvaluationCase, 'key' | 'input' | 'history' | 'tags' | 'expect'>) {
  return {
    id: item.key, input: item.input,
    ...(item.history.length ? { history: item.history } : {}), ...(item.tags.length ? { tags: item.tags } : {}), ...(item.expect ? { expect: item.expect } : {}),
  };
}

/** Adds a case, or changes one (`editing`): its identifier within the set, what the user says, the conversation before it, its tags and what is
 *  expected. A changed case is put back whole; whether it runs stays as it is. */
function CaseDialog({ set, editing, onClose }: { set: EvaluationSet; editing?: EvaluationCase; onClose: () => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const ws = useRequiredWorkspace().slug;
  const expectErrors = useExpectErrors();
  const [caseKey, setCaseKey] = useState(editing?.key ?? '');
  const [input, setInput] = useState(editing?.input ?? '');
  const [history, setHistory] = useState<EvaluationTurn[]>(editing?.history ?? []);
  const [tags, setTags] = useState(editing?.tags.join(', ') ?? '');
  const [expect, setExpect] = useState<ExpectDraft>(() => expectDraft(editing?.expect));
  // Until the expectations are changed here, a changed case keeps the ones it has, as they are: the component may know a part of `expect`
  // this form has no field for.
  const [expectChanged, setExpectChanged] = useState(false);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [expectProblem, setExpectProblem] = useState<string | undefined>();
  const invalid = (field: string) => (errors[field] ? { validationMessage: errors[field], validationState: 'error' as const } : {});
  const kept = editing !== undefined && !expectChanged;
  const checked = kept ? { expect: editing.expect, errors: {} } : toExpect(expect);
  return (
    <FormDialog open title={editing ? t('operate.eval.case.editTitle', { key: editing.key }) : t('operate.eval.case.newTitle', { name: set.name })}
      submitLabel={editing ? t('operate.eval.case.save') : t('operate.eval.case.add')}
      submitDisabled={caseKey.trim() === '' || input.trim() === '' || history.some((h) => h.text.trim() === '')} onClose={onClose}
      onSubmit={async () => {
        if (Object.keys(checked.errors).length > 0) return false;
        const body = caseBody({ key: caseKey.trim(), input, history, tags: commas(tags), expect: checked.expect });
        try {
          if (editing) {
            // Another identifier renames the case; `enabled` is left out, so whether the case runs stays.
            await api.PUT('/api/v1/workspaces/{workspace}/evaluation-sets/{set}/cases/{key}', { params: { path: { workspace: ws, set: set.slug, key: editing.key } }, body });
          } else {
            await api.POST('/api/v1/workspaces/{workspace}/evaluation-sets/{set}/cases', { params: { path: { workspace: ws, set: set.slug } }, body });
          }
        } catch (e) {
          if (isApiError(e, 'studio.evaluation.case_exists')) {
            setErrors({ key: t('operate.eval.case.exists') });
            return false;
          }
          const problems = fieldProblems(e);
          const forKey = problems.find((p) => p.field === 'id');
          const forCases = problems.find((p) => p.field === 'cases');
          if (!forKey && !forCases) throw e;
          if (forKey) setErrors({ key: forKey.message });
          setExpectProblem(forCases?.message);
          return false;
        }
        void client.invalidateQueries({ queryKey: key(ws, 'evaluation') });
        notify.success(editing ? t('operate.eval.case.changed', { key: caseKey.trim() }) : t('operate.eval.case.added', { key: caseKey.trim() }));
        return true;
      }}>
      <Field label={t('operate.eval.case.key')} hint={t('operate.eval.case.keyHint')} required {...invalid('key')}>
        <Input value={caseKey} onChange={(_, d) => { setCaseKey(d.value); setErrors({}); }} spellCheck={false} />
      </Field>
      <Field label={t('operate.eval.case.input')} required>
        <Textarea value={input} onChange={(_, d) => setInput(d.value)} resize="vertical" />
      </Field>
      <div role="group" aria-label={t('operate.eval.case.history')} style={{ display: 'grid', gap: tokens.spacingVerticalXS }}>
        <Text weight="semibold">{t('operate.eval.case.history')}</Text>
        <Caption1 className={styles.muted}>{t('operate.eval.case.historyHint')}</Caption1>
        {history.map((h, i) => (
          // The messages have no identity but their place: one is only added at the end or removed.
          <div key={i} className={styles.turn}>
            <Field label={t('operate.eval.case.role', { n: i + 1 })}>
              <Select value={h.role} onChange={(_, d) => setHistory(history.map((x, j) => (j === i ? { ...x, role: d.value as EvaluationTurn['role'] } : x)))}>
                <option value="user">{t('operate.eval.case.roleUser')}</option>
                <option value="assistant">{t('operate.eval.case.roleAssistant')}</option>
                <option value="system">{t('operate.eval.case.roleSystem')}</option>
              </Select>
            </Field>
            <Field label={t('operate.eval.case.text', { n: i + 1 })}>
              <Input value={h.text} onChange={(_, d) => setHistory(history.map((x, j) => (j === i ? { ...x, text: d.value } : x)))} />
            </Field>
            <Button appearance="subtle" icon={<DismissRegular />} aria-label={t('operate.eval.case.removeMessage', { n: i + 1 })}
              onClick={() => setHistory(history.filter((_, j) => j !== i))} />
          </div>
        ))}
        <span><Button size="small" icon={<AddRegular />} onClick={() => setHistory([...history, { role: history.at(-1)?.role === 'user' ? 'assistant' : 'user', text: '' }])}>{t('operate.eval.case.addMessage')}</Button></span>
      </div>
      <Field label={t('operate.eval.case.tags')} hint={t('operate.eval.case.tagsHint')}>
        <Input value={tags} onChange={(_, d) => setTags(d.value)} />
      </Field>
      <ExpectEditor value={expect} onChange={(next) => { setExpect(next); setExpectChanged(true); setExpectProblem(undefined); }} errors={expectErrors(checked.errors)} problem={expectProblem} />
    </FormDialog>
  );
}

async function readText(file: File): Promise<string> {
  if (typeof file.text === 'function') return file.text();
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result ?? ''));
    reader.onerror = () => reject(reader.error ?? new Error('The file could not be read.'));
    reader.readAsText(file);
  });
}

/** Imports the component's .json or .jsonl file of cases, after the set's cases or in their place. */
function ImportDialog({ set, onClose }: { set: EvaluationSet; onClose: () => void }) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const notify = useNotify();
  const ws = useRequiredWorkspace().slug;
  const [file, setFile] = useState<File | null>(null);
  const [replace, setReplace] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  return (
    <FormDialog open title={t('operate.eval.import.title', { name: set.name })} submitLabel={replace ? t('operate.eval.import.replace') : t('operate.eval.import.submit')}
      submitDisabled={file === null} onClose={onClose}
      onSubmit={async () => {
        if (!file) return false;
        try {
          const done = (await api.POST('/api/v1/workspaces/{workspace}/evaluation-sets/{set}/cases:import', {
            params: { path: { workspace: ws, set: set.slug } }, body: { text: await readText(file), replace },
          })).data!;
          void client.invalidateQueries({ queryKey: key(ws, 'evaluation') });
          notify.success(t('operate.eval.import.done', { count: Number(done.imported), cases: Number(done.cases) }));
          return true;
        } catch (e) {
          const found = fieldProblems(e).find((p) => p.field === 'cases' || p.field === 'text');
          if (!found) throw e;
          setProblem(found.message);
          return false;
        }
      }}>
      <Text>{t('operate.eval.import.body')}</Text>
      <DropZone accept={['.json', '.jsonl', 'application/json', 'application/x-ndjson']} maxBytes={10_000_000} describe={() => t('operate.eval.import.drop')}
        browseLabel={t('operate.eval.import.choose')} onFiles={(files) => { setFile(files[0] ?? null); setProblem(null); }} />
      {file && <Caption1 role="status">{t('operate.eval.import.chosen', { name: file.name })}</Caption1>}
      {problem && <MessageBar intent="error" layout="multiline"><MessageBarBody>{problem}</MessageBarBody></MessageBar>}
      <Field label={t('operate.eval.import.how')}>
        <RadioGroup value={replace ? 'replace' : 'add'} onChange={(_, d) => setReplace(d.value === 'replace')}>
          <Radio value="add" label={t('operate.eval.import.add')} />
          <Radio value="replace" label={t('operate.eval.import.replaceAll', { count: set.cases })} />
        </RadioGroup>
      </Field>
    </FormDialog>
  );
}

function CaseCard({ ws, item, canChange, switching, onSwitch, onEdit, onDelete }: {
  ws: string; item: EvaluationCase; canChange: boolean; switching: boolean; onSwitch: (enabled: boolean) => void; onEdit: () => void; onDelete: () => void;
}) {
  const { t } = useTranslation();
  const styles = useStyles();
  const describe = useDescribeExpect();
  return (
    <Card className={styles.card} role="group" aria-label={item.key} style={{ marginBlockEnd: 0 }}>
      <div className={styles.head}>
        <span className={styles.row}>
          <Text weight="semibold">{item.key}</Text>
          {!item.enabled && <Badge appearance="tint" color="subtle">{t('operate.eval.case.notRun')}</Badge>}
          {item.tags.map((tag) => <Badge key={tag} appearance="outline">{tag}</Badge>)}
        </span>
        {canChange && (
          <span className={styles.row}>
            <Switch checked={item.enabled} disabled={switching} label={t('operate.eval.case.runNamed', { key: item.key })} onChange={(_, d) => onSwitch(d.checked)} />
            <Button appearance="subtle" icon={<EditRegular />} aria-label={t('operate.eval.case.editNamed', { key: item.key })} onClick={onEdit} />
            <Button appearance="subtle" icon={<DeleteRegular />} aria-label={t('operate.eval.case.deleteNamed', { key: item.key })} onClick={onDelete} />
          </span>
        )}
      </div>
      <Text className={styles.grow}>{item.input}</Text>
      {item.history.length > 0 && <Caption1 className={styles.muted}>{t('operate.eval.case.after', { count: item.history.length })}</Caption1>}
      <ul className={styles.lines} aria-label={t('operate.eval.case.expectedOf', { key: item.key })}>
        {describe(item.expect).map((line) => <li key={line}><Caption1>{line}</Caption1></li>)}
      </ul>
      {item.sourceRun && <Caption1>{t('operate.eval.case.fromRun')} <RouterLink to={`/w/${ws}/runs/${item.sourceRun}`}>{item.sourceRun}</RouterLink></Caption1>}
    </Card>
  );
}

/** A set's page: what it evaluates and how, and its cases. */
export function EvaluationSetPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const client = useQueryClient();
  const notify = useNotify();
  const { set: slug = '' } = useParams();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canChange = atLeast(workspace.role, 'builder');
  const set = useQuery({
    queryKey: key(ws, 'evaluation', 'set', slug),
    queryFn: async ({ signal }) => asEvaluationSet((await api.GET('/api/v1/workspaces/{workspace}/evaluation-sets/{set}', { signal, params: { path: { workspace: ws, set: slug } } })).data!),
  });
  const cases = useInfiniteQuery({
    queryKey: key(ws, 'evaluation', 'set', slug, 'cases'),
    initialPageParam: undefined as string | undefined,
    queryFn: async ({ signal, pageParam }) => {
      const page = (await api.GET('/api/v1/workspaces/{workspace}/evaluation-sets/{set}/cases', {
        signal, params: { path: { workspace: ws, set: slug }, query: { limit: 200, ...(pageParam ? { cursor: pageParam } : {}) } },
      })).data!;
      return { items: page.items.map(asEvaluationCase), next: page.nextCursor ?? undefined };
    },
    getNextPageParam: (last) => last.next,
  });
  const [dialog, setDialog] = useState<'edit' | 'case' | 'import' | 'delete' | null>(null);
  const [deletingCase, setDeletingCase] = useState<EvaluationCase | null>(null);
  const [editingCase, setEditingCase] = useState<EvaluationCase | null>(null);
  // Switching a case on or off puts the case back as it is with `enabled` beside it: undone by the switch itself, so not confirmed.
  const switchCase = useMutation({
    mutationFn: async ({ item, enabled }: { item: EvaluationCase; enabled: boolean }) => {
      await api.PUT('/api/v1/workspaces/{workspace}/evaluation-sets/{set}/cases/{key}', {
        params: { path: { workspace: ws, set: slug, key: item.key } }, body: { ...caseBody(item), enabled },
      });
    },
    onSuccess: () => client.invalidateQueries({ queryKey: key(ws, 'evaluation', 'set', slug, 'cases') }),
    // A case someone else deleted or renamed meanwhile: the refusal is said, and the cases are read again.
    onError: (error) => { notify.error(error); void client.invalidateQueries({ queryKey: key(ws, 'evaluation', 'set', slug, 'cases') }); },
  });
  const [inUse, setInUse] = useState<string | null>(null);
  const [exporting, setExporting] = useState<unknown>(null);

  const back = <RouterLink className={styles.back} to={`/w/${ws}/operate/evaluation?set=${encodeURIComponent(slug)}`}><ArrowLeftRegular aria-hidden />{t('operate.eval.back')}</RouterLink>;
  if (set.isPending) return <div>{back}<SkeletonBlock lines={5} label={t('app.loading')} /></div>;
  if (set.error) return <div>{back}<ErrorState error={set.error} onRetry={() => void set.refetch()} /></div>;
  const s = set.data;
  const items = cases.data?.pages.flatMap((p) => p.items) ?? [];
  const download = async (format: 'jsonl' | 'json') => {
    setExporting(null);
    try {
      const answer = await api.GET('/api/v1/workspaces/{workspace}/evaluation-sets/{set}/cases:export', {
        params: { path: { workspace: ws, set: s.slug }, query: format === 'json' ? { format } : {} }, parseAs: 'blob',
      });
      saveBlob(fileNameOf(answer.response, `${s.slug}.${format}`), answer.data as Blob);
    } catch (e) {
      setExporting(e);
    }
  };
  return (
    <div>
      {back}
      <Card className={styles.card} role="region" aria-label={s.name}>
        <div className={styles.head}>
          <Subtitle2 as="h2">{s.name}</Subtitle2>
          {canChange && (
            <span className={styles.row}>
              <Button icon={<EditRegular />} onClick={() => setDialog('edit')}>{t('operate.eval.edit')}</Button>
              <Button appearance="subtle" icon={<DeleteRegular />} onClick={() => { setInUse(null); setDialog('delete'); }}>{t('operate.eval.delete')}</Button>
            </span>
          )}
        </div>
        <Text>{t('operate.eval.evaluates', { design: s.solution ? `${s.solution}/${s.design}` : s.design })}</Text>
        <Caption1>{t('operate.eval.mustPass', { percent: formatPercent(s.minPassRate) })}</Caption1>
        <Caption1>{s.graders.length > 0 ? t('operate.eval.gradedBy', { graders: s.graders.map((g) => graderText(t, g)).join(', ') }) : t('operate.eval.rulesOnly')}</Caption1>
        {s.agent && <Caption1 className={styles.muted}>{t('operate.eval.agent', { agent: s.agent })}</Caption1>}
        {s.createdAt && <Caption1 className={styles.muted}>{t('operate.eval.made', { when: formatDate(s.createdAt) })}</Caption1>}
      </Card>
      <section aria-labelledby="eval-cases-heading">
        <div className={styles.head} style={{ marginBlockEnd: tokens.spacingVerticalM }}>
          <Subtitle2 as="h2" id="eval-cases-heading">{t('operate.eval.casesCount', { count: s.cases })}</Subtitle2>
          <span className={styles.row}>
            {canChange && <Button icon={<AddRegular />} onClick={() => setDialog('case')}>{t('operate.eval.case.add')}</Button>}
            {canChange && <Button icon={<ArrowUploadRegular />} onClick={() => setDialog('import')}>{t('operate.eval.import.open')}</Button>}
            <Button icon={<ArrowDownloadRegular />} disabled={s.cases === 0} onClick={() => void download('jsonl')}>{t('operate.eval.export.jsonl')}</Button>
            <Button appearance="subtle" disabled={s.cases === 0} onClick={() => void download('json')}>{t('operate.eval.export.json')}</Button>
          </span>
        </div>
        {exporting !== null && <ErrorState error={exporting} compact />}
        {cases.isPending ? <SkeletonRows rows={3} label={t('app.loading')} />
          : cases.error ? <ErrorState error={cases.error} onRetry={() => void cases.refetch()} />
            : items.length === 0 ? (
              canChange ? (
                <EmptyState icon={BeakerRegular} title={t('operate.eval.case.none')} body={t('operate.eval.case.noneBody')} compact
                  action={<Button appearance="primary" icon={<AddRegular />} onClick={() => setDialog('case')}>{t('operate.eval.case.add')}</Button>} />
              ) : <EmptyState icon={BeakerRegular} title={t('operate.eval.case.none')} compact />
            ) : (
              <ul className={styles.list} aria-label={t('operate.eval.case.listOf', { name: s.name })}>
                {items.map((c) => (
                  <li key={c.id}>
                    <CaseCard ws={ws} item={c} canChange={canChange} switching={switchCase.isPending && switchCase.variables.item.id === c.id}
                      onSwitch={(enabled) => switchCase.mutate({ item: c, enabled })} onEdit={() => setEditingCase(c)} onDelete={() => setDeletingCase(c)} />
                  </li>
                ))}
              </ul>
            )}
        {cases.hasNextPage && <Button style={{ marginBlockStart: tokens.spacingVerticalM }} disabled={cases.isFetchingNextPage} onClick={() => void cases.fetchNextPage()}>{t('operate.eval.case.more')}</Button>}
      </section>
      {dialog === 'edit' && <SetDialog set={s} onClose={() => setDialog(null)} onSaved={(saved) => { client.setQueryData(key(ws, 'evaluation', 'set', slug), saved); notify.success(t('operate.eval.saved', { name: saved.name })); }} />}
      {dialog === 'case' && <CaseDialog set={s} onClose={() => setDialog(null)} />}
      {editingCase && <CaseDialog key={editingCase.id} set={s} editing={editingCase} onClose={() => setEditingCase(null)} />}
      {dialog === 'import' && <ImportDialog set={s} onClose={() => setDialog(null)} />}
      <ConfirmDialog open={dialog === 'delete'} title={t('operate.eval.deleteTitle', { name: s.name })} confirmLabel={t('operate.eval.delete')} danger onClose={() => setDialog(null)}
        onConfirm={async () => {
          try {
            await api.DELETE('/api/v1/workspaces/{workspace}/evaluation-sets/{set}', { params: { path: { workspace: ws, set: s.slug } } });
          } catch (error) {
            if (isApiError(error, 'studio.evaluation.set_in_use')) setInUse(error.problem.details?.apps?.split(',').join(', ') ?? '');
            throw error;
          }
          client.removeQueries({ queryKey: key(ws, 'evaluation', 'set', slug) });
          void client.invalidateQueries({ queryKey: key(ws, 'evaluation') });
          notify.success(t('operate.eval.deleted', { name: s.name }));
          void navigate(`/w/${ws}/operate/evaluation`);
        }}>
        <Text>{t('operate.eval.deleteBody', { count: s.cases })}</Text>
        {inUse && <MessageBar intent="warning"><MessageBarBody>{t('operate.eval.inUse', { apps: inUse })}</MessageBarBody></MessageBar>}
      </ConfirmDialog>
      <ConfirmDialog open={deletingCase !== null} title={t('operate.eval.case.deleteTitle', { key: deletingCase?.key ?? '' })} confirmLabel={t('operate.eval.case.delete')} danger
        onClose={() => setDeletingCase(null)}
        onConfirm={async () => {
          if (!deletingCase) return;
          await api.DELETE('/api/v1/workspaces/{workspace}/evaluation-sets/{set}/cases/{key}', { params: { path: { workspace: ws, set: s.slug, key: deletingCase.key } } });
          void client.invalidateQueries({ queryKey: key(ws, 'evaluation') });
        }}>
        <Text>{t('operate.eval.case.deleteBody')}</Text>
      </ConfirmDialog>
    </div>
  );
}
