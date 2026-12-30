// Save as template (STU-EXT-3; T12.2): a solution's package, as its export writes it (its designs' drafts and the catalogue items they use,
// without any secret), added to the workspace's own templates in the gallery under the solution's name. An administrator's or the owner's.
import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { areaKey } from '@/api/keys';
import type { Solution } from '@/api/pending';
import { fieldProblems } from '@/forms/serverErrors';
import { FormDialog } from '@/ui/Dialogs';
import { Field, Input, MessageBar, MessageBarBody, Text } from '@/ui/primitives';
import { useNotify } from '@/ui/Toaster';

export function SaveAsTemplateDialog({ workspace, solution, open, onClose }: { workspace: string; solution: Solution | undefined; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const notify = useNotify();
  const [category, setCategory] = useState('');
  const [refused, setRefused] = useState<{ category?: string; other: string[] }>({ other: [] });
  const tooLong = category.trim().length > 40;
  return (
    <FormDialog open={open && solution !== undefined} title={t('solution.saveTemplate.title', { name: solution?.name ?? '' })} submitLabel={t('solution.saveTemplate.submit')}
      submitDisabled={tooLong} onClose={() => { setCategory(''); setRefused({ other: [] }); onClose(); }}
      onSubmit={async () => {
        setRefused({ other: [] });
        const exported = (await api.POST('/api/v1/workspaces/{workspace}/solutions/{solution}:export', { params: { path: { workspace, solution: solution!.slug } }, body: {} })).data!;
        const blob = (exported.result as { blob?: string } | undefined)?.blob;
        if (!blob) {
          setRefused({ other: [t('solution.saveTemplate.notReady')] });
          return false;
        }
        try {
          await api.POST('/api/v1/workspaces/{workspace}/gallery', { params: { path: { workspace } }, body: { blob, ...(category.trim() ? { category: category.trim() } : {}) } });
        } catch (error) {
          const problems = fieldProblems(error);
          if (problems.length === 0) throw error;
          setRefused({
            ...(problems.some((p) => p.field === 'category') ? { category: problems.find((p) => p.field === 'category')!.message } : {}),
            other: problems.filter((p) => p.field !== 'category').map((p) => p.message),
          });
          return false;
        }
        await client.invalidateQueries({ queryKey: areaKey(workspace, 'gallery') });
        notify.success(t('solution.saveTemplate.saved', { name: solution!.name }));
        setCategory('');
        return true;
      }}>
      <Text block>{t('solution.saveTemplate.intro')}</Text>
      <Field label={t('form.optional', { label: t('solution.saveTemplate.category') })} hint={t('solution.saveTemplate.categoryHint')}
        validationMessage={tooLong ? t('solution.saveTemplate.categoryTooLong') : refused.category ?? null}>
        <Input value={category} onChange={(_, d) => setCategory(d.value)} />
      </Field>
      {refused.other.length > 0 && (
        <MessageBar intent="error" layout="multiline">
          <MessageBarBody>{refused.other.join(' ')}</MessageBarBody>
        </MessageBar>
      )}
    </FormDialog>
  );
}
