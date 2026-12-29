// The short form of creating a solution from a template (T12.2): a field for each thing the template asks, and the mapping of the choices.
import { screen, waitFor } from '@testing-library/react';
import { useState } from 'react';
import { describe, expect, it } from 'vitest';
import type { GalleryTemplate } from '@/api/pending';
import { renderUi } from '@/test/render';
import { mappingOf, TemplateShortForm } from './TemplateShortForm';

const asking: GalleryTemplate = {
  id: 'document-qa', name: 'Question answering', kind: 'agent', description: 'Answers from documents.',
  document: { schemaVersion: '2.0', kind: 'agent', nodes: [], edges: [] } as unknown as GalleryTemplate['document'],
  asks: { models: ['default'], bindings: ['main'] },
};

function Form({ template, seen }: { template: GalleryTemplate; seen: (mapping: ReturnType<typeof mappingOf>) => void }) {
  const [model, setModel] = useState('');
  const [binding, setBinding] = useState('');
  seen(mappingOf(template, model, binding));
  return <TemplateShortForm workspace="default" template={template} model={model} binding={binding} onModel={setModel} onBinding={setBinding} />;
}

describe('TemplateShortForm', () => {
  it('asks the model and the binding a template names, and maps every name of each to the choice', async () => {
    let mapping: ReturnType<typeof mappingOf>;
    const { user } = renderUi(<Form template={asking} seen={(m) => { mapping = m; }} />, { route: '/w/default/solutions' });

    const model = screen.getByRole('combobox', { name: /Model/ });
    const binding = screen.getByRole('combobox', { name: /Knowledge/ });
    expect(mapping).toBeUndefined();
    await waitFor(() => expect(model.querySelectorAll('option').length).toBeGreaterThan(1));
    await waitFor(() => expect(binding.querySelectorAll('option').length).toBeGreaterThan(1));
    await user.selectOptions(model, 'openai/gpt-5');
    await user.selectOptions(binding, 'main');

    expect(mapping).toEqual({ models: { default: 'openai/gpt-5' }, bindings: { main: 'main' } });
  });

  it('asks nothing of a template that names nothing to map', () => {
    renderUi(<TemplateShortForm workspace="default" template={{ ...asking, asks: { models: [], bindings: [] } }} model="" binding="" onModel={() => {}} onBinding={() => {}} />,
      { route: '/w/default/solutions' });

    expect(screen.queryByRole('combobox')).toBeNull();
    expect(mappingOf(undefined, 'x', 'y')).toBeUndefined();
    expect(mappingOf({ ...asking, asks: { models: ['default'], bindings: [] } }, 'route:fast', 'main')).toEqual({ models: { default: 'route:fast' } });
  });
});
