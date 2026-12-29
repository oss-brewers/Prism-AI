// The short form of creating a solution from a template (T12.2): which model route the template's designs use, and which context binding its
// context layers are on. Each field appears only when the template asks it; left as it is, a model stays the template's own (the workspace's
// default model) and a binding is the workspace's only one, as the server maps it.
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { useModels } from '@/api/hooks/solutions';
import type { GalleryTemplate } from '@/api/pending';
import { Field, Select } from '@/ui/primitives';

/** What the short form maps: the package's names to the workspace's. */
export interface TemplateMapping {
  models?: Record<string, string>;
  bindings?: Record<string, string>;
}

/** The mapping of the choices made: every model target of the template to the model chosen, every binding to the binding chosen. */
export function mappingOf(template: GalleryTemplate | null | undefined, model: string, binding: string): TemplateMapping | undefined {
  if (!template?.asks) return undefined;
  const mapping: TemplateMapping = {};
  if (model !== '' && template.asks.models.length > 0) mapping.models = Object.fromEntries(template.asks.models.map((m) => [m, model]));
  if (binding !== '' && template.asks.bindings.length > 0) mapping.bindings = Object.fromEntries(template.asks.bindings.map((b) => [b, binding]));
  return mapping.models || mapping.bindings ? mapping : undefined;
}

export function TemplateShortForm({ workspace, template, model, binding, onModel, onBinding }: {
  workspace: string; template: GalleryTemplate | null | undefined; model: string; binding: string;
  onModel: (model: string) => void; onBinding: (binding: string) => void;
}) {
  const { t } = useTranslation();
  const asksModel = (template?.asks?.models.length ?? 0) > 0;
  const asksBinding = (template?.asks?.bindings.length ?? 0) > 0;
  const models = useModels(workspace);
  const bindings = useQuery({
    queryKey: key(workspace, 'context', 'bindings'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/context-bindings', { signal, params: { path: { workspace } } })).data!,
    enabled: asksBinding,
  });
  const bindingItems = (bindings.data as { items?: { id: string; name: string }[] } | undefined)?.items ?? [];
  return (
    <>
      {asksModel && (
        <Field label={t('solutions.shortForm.model')} hint={t('solutions.shortForm.modelHint')}>
          <Select value={model} onChange={(_, d) => onModel(d.value)}>
            <option value="">{t('solutions.shortForm.templateModel')}</option>
            {(models.data?.items ?? []).map((m) => <option key={m.id} value={m.id}>{m.name}</option>)}
          </Select>
        </Field>
      )}
      {asksBinding && (
        <Field label={t('solutions.shortForm.binding')} hint={t('solutions.shortForm.bindingHint')}>
          <Select value={binding} onChange={(_, d) => onBinding(d.value)}>
            <option value="">{t('solutions.shortForm.onlyBinding')}</option>
            {bindingItems.map((b) => <option key={b.id} value={b.id}>{b.name}</option>)}
          </Select>
        </Field>
      )}
    </>
  );
}
