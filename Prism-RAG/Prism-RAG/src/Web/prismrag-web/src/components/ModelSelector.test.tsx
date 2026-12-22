import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { describe, expect, it, vi } from 'vitest';

import { AppProviders } from '@/app/AppProviders';
import { findAccessibilityViolations } from '@/test/a11y';
import { render } from '@testing-library/react';

import { ModelSelector, canDo, type SelectableModel } from './ModelSelector';

const models: SelectableModel[] = [
  {
    reference: 'gpt-4o@main@openai',
    name: 'gpt-4o',
    instanceName: 'main',
    providerId: 'openai',
    capabilities: ['chat', 'vision', 'tools'],
  },
  { reference: 'mini@main@openai', name: 'mini', instanceName: 'main', providerId: 'openai', capabilities: ['chat'] },
  {
    reference: 'llama@local@ollama',
    name: 'llama',
    instanceName: 'local',
    providerId: 'ollama',
    capabilities: ['chat'],
  },
  {
    reference: 'embed@main@openai',
    name: 'embed',
    instanceName: 'main',
    providerId: 'openai',
    capabilities: ['embedding'],
  },
];

function renderSelector(ui: React.ReactElement) {
  // The empty state links to the settings, so the selector is rendered inside a router.
  const router = createMemoryRouter([{ path: '/', element: ui }]);
  return render(
    <AppProviders>
      <RouterProvider router={router} />
    </AppProviders>,
  );
}

describe('ModelSelectorTests', () => {
  it('filters by capability and groups by provider and instance', async () => {
    const { container } = renderSelector(
      <ModelSelector label="Chat" capability="chat" models={models} value={undefined} onChange={vi.fn()} />,
    );

    await userEvent.click(screen.getByRole('combobox', { name: 'Chat' }));

    expect(screen.getAllByRole('option').map((option) => option.textContent)).toEqual(['gpt-4o', 'mini', 'llama']);
    expect(screen.getByRole('group', { name: 'openai · main' })).toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'ollama · local' })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: 'embed' })).not.toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('marks the default and reports the model chosen', async () => {
    const change = vi.fn();
    renderSelector(
      <ModelSelector
        label="Chat"
        capability="chat"
        models={models}
        value="mini@main@openai"
        defaultModel="mini@main@openai"
        onChange={change}
      />,
    );

    expect(screen.getByRole('combobox', { name: 'Chat' })).toHaveTextContent('mini (default)');
    await userEvent.click(screen.getByRole('combobox', { name: 'Chat' }));
    await userEvent.click(screen.getByRole('option', { name: 'llama' }));

    expect(change).toHaveBeenCalledWith('llama@local@ollama');
  });

  it('guides to the settings when no model can do the capability', () => {
    renderSelector(
      <ModelSelector label="Rerank" capability="rerank" models={models} value={undefined} onChange={vi.fn()} />,
    );

    expect(screen.getByRole('status')).toHaveTextContent('No model of the workspace can do this yet.');
    expect(screen.getByRole('link', { name: 'Set up models' })).toHaveAttribute('href', '/settings/models');
  });

  it('needs both chat and vision for vision', () => {
    const model = { reference: 'm@i@p', name: 'm', instanceName: 'i', providerId: 'p' };
    expect(canDo({ ...model, capabilities: ['chat', 'vision'] }, 'vision')).toBe(true);
    expect(canDo({ ...model, capabilities: ['chat'] }, 'vision')).toBe(false);
  });
});
