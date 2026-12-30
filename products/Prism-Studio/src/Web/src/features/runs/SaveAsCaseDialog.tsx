// "Save as a case" on a run's page (T11.5; design 09, section 1.4: from a run to a case): the run's input becomes a case of a set of the run's
// design and, unless the builder corrects it, what the run did is what is expected. Studio may not keep a run's input: then it is given here.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink } from 'react-router';
import { api } from '@/api/client';
import { asEvaluationSet } from '@/api/evaluation';
import { key } from '@/api/keys';
import { fieldProblems } from '@/forms/serverErrors';
import { useRequiredWorkspace } from '@/lib/session';
import { FormDialog } from '@/ui/Dialogs';
import { Field, Input, MessageBar, MessageBarBody, Radio, RadioGroup, Select, Text, Textarea } from '@/ui/primitives';
import { ErrorState, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { emptyExpect, ExpectEditor, toExpect, useExpectErrors, type ExpectDraft } from '@/forms/ExpectEditor';

export interface SaveAsCaseDialogProps {
  run: { id: string; design?: { id?: string; slug: string } | undefined };
  onClose: () => void;
}

export function SaveAsCaseDialog({ run, onClose }: SaveAsCaseDialogProps) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const notify = useNotify();
  const ws = useRequiredWorkspace().slug;
  const expectErrors = useExpectErrors();
  const sets = useQuery({
    queryKey: key(ws, 'evaluation', 'sets'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/evaluation-sets', { signal, params: { path: { workspace: ws } } })).data!.items.map(asEvaluationSet),
  });
  // A set evaluates one design: only a set of the run's design takes it.
  const fitting = (sets.data ?? []).filter((s) => run.design !== undefined && (s.designId !== undefined && run.design.id !== undefined ? s.designId === run.design.id : s.design === run.design.slug));
  const [chosen, setChosen] = useState('');
  const set = fitting.find((s) => s.slug === chosen) ?? fitting[0];
  const [caseKey, setCaseKey] = useState('');
  const [input, setInput] = useState('');
  const [tags, setTags] = useState('');
  const [correct, setCorrect] = useState(false);
  const [expect, setExpect] = useState<ExpectDraft>(emptyExpect);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [expectProblem, setExpectProblem] = useState<string | undefined>();
  const invalid = (field: string) => (errors[field] ? { validationMessage: errors[field], validationState: 'error' as const } : {});
  const checked = toExpect(expect);
  return (
    <FormDialog open title={t('operate.eval.save.title', { run: run.id })} submitLabel={t('operate.eval.save.submit')} submitDisabled={set === undefined} onClose={onClose}
      onSubmit={async () => {
        if (!set) return false;
        if (correct && Object.keys(checked.errors).length > 0) return false;
        const tagList = tags.split(',').map((x) => x.trim()).filter(Boolean);
        const body = {
          run: run.id,
          ...(caseKey.trim() ? { key: caseKey.trim() } : {}), ...(input.trim() ? { input } : {}), ...(tagList.length ? { tags: tagList } : {}),
          // An empty correction expects the run to complete; no correction expects what the run did.
          ...(correct ? { expect: checked.expect ?? {} } : {}),
        };
        try {
          await api.POST('/api/v1/workspaces/{workspace}/evaluation-sets/{set}/cases:from-run', { params: { path: { workspace: ws, set: set.slug } }, body });
        } catch (e) {
          const problems = fieldProblems(e);
          const placed = Object.fromEntries(problems.filter((p) => p.field === 'key' || p.field === 'input').map((p) => [p.field, p.message]));
          const forExpect = problems.find((p) => p.field === 'cases' || p.field === 'expect');
          if (Object.keys(placed).length === 0 && !forExpect) throw e;
          setErrors(placed);
          if (forExpect) {
            setCorrect(true);
            setExpectProblem(forExpect.message);
          }
          return false;
        }
        void client.invalidateQueries({ queryKey: key(ws, 'evaluation') });
        notify.success(t('operate.eval.save.done', { name: set.name }));
        return true;
      }}>
      {sets.isPending ? <SkeletonRows rows={2} label={t('app.loading')} />
        : sets.error ? <ErrorState error={sets.error} onRetry={() => void sets.refetch()} compact />
          : set === undefined ? (
            <MessageBar intent="info" layout="multiline">
              <MessageBarBody>
                {t('operate.eval.save.noSet', { design: run.design?.slug ?? '' })}{' '}
                <RouterLink to={`/w/${ws}/operate/evaluation`}>{t('operate.eval.save.openEvaluation')}</RouterLink>
              </MessageBarBody>
            </MessageBar>
          ) : (
            <>
              <Field label={t('operate.eval.save.set')} required>
                <Select value={set.slug} onChange={(_, d) => setChosen(d.value)}>
                  {fitting.map((s) => <option key={s.slug} value={s.slug}>{s.name}</option>)}
                </Select>
              </Field>
              <Field label={t('operate.eval.case.key')} hint={t('operate.eval.save.keyHint')} {...invalid('key')}>
                <Input value={caseKey} onChange={(_, d) => { setCaseKey(d.value); setErrors({}); }} spellCheck={false} />
              </Field>
              <Field label={t('operate.eval.case.input')} hint={t('operate.eval.save.inputHint')} {...invalid('input')}>
                <Textarea value={input} onChange={(_, d) => { setInput(d.value); setErrors({}); }} resize="vertical" />
              </Field>
              <Field label={t('operate.eval.case.tags')} hint={t('operate.eval.case.tagsHint')}>
                <Input value={tags} onChange={(_, d) => setTags(d.value)} />
              </Field>
              <Field label={t('operate.eval.save.expected')}>
                <RadioGroup value={correct ? 'correct' : 'asRun'} onChange={(_, d) => setCorrect(d.value === 'correct')}>
                  <Radio value="asRun" label={t('operate.eval.save.asRun')} />
                  <Radio value="correct" label={t('operate.eval.save.correct')} />
                </RadioGroup>
              </Field>
              {correct && <ExpectEditor value={expect} onChange={(next) => { setExpect(next); setExpectProblem(undefined); }} errors={expectErrors(checked.errors)} problem={expectProblem} />}
              {!correct && <Text size={200}>{t('operate.eval.save.asRunHint')}</Text>}
            </>
          )}
    </FormDialog>
  );
}
