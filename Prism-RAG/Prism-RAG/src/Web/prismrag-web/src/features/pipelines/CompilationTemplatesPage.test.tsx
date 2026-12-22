import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import type { TemplateGroup } from '@/api/compilation';
import { findAccessibilityViolations } from '@/test/a11y';
import { answer, signedIn } from '@/test/api';
import { findDialog, renderRoutes } from '@/test/render';

import { CompilationTemplatesPage, settingsOf } from './CompilationTemplatesPage';

function group(change: Partial<TemplateGroup> = {}): TemplateGroup {
  return {
    id: 'g1',
    name: 'Contracts',
    description: null,
    sharingScope: 'workspace',
    templates: [{ kind: 'page_index', globalRules: 'Use British English.', settings: { maxDepth: 3 } }],
    ownerUserId: 'usr_01',
    createdAt: '2026-12-03T09:00:00Z',
    updatedAt: '2026-12-03T09:00:00Z',
    ...change,
  };
}

function templateAnswers(groups: TemplateGroup[] = [group()]) {
  signedIn();
  answer('get', '/api/v1/compilation-template-groups', groups);
  answer('get', '/api/v1/compilation-templates/builtins', [
    {
      kind: 'page_index',
      compiler: 'compilation.page_index',
      displayName: 'Page index',
      scope: 'document',
      optionsSchema: {
        type: 'object',
        properties: {
          maxDepth: { type: 'integer', title: 'Deepest heading level indexed', minimum: 1, maximum: 8 },
          globalRules: { type: 'string' },
        },
      },
    },
    {
      kind: 'tree',
      compiler: 'compilation.tree',
      displayName: 'Tree of summaries',
      scope: 'document',
      optionsSchema: {
        type: 'object',
        properties: {
          claims: { type: 'boolean', title: 'Extract claims' },
          prompt: { type: 'string', title: 'Prompt' },
        },
      },
    },
  ]);
}

function renderPage() {
  return renderRoutes(
    [{ path: '/compilation-templates', element: <CompilationTemplatesPage /> }],
    '/compilation-templates',
  );
}

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
});

describe('CompilationTemplatesPageTests', () => {
  it('lists the groups with their kinds and sharing, and is accessible', async () => {
    templateAnswers();
    const { container } = renderPage();

    const table = await screen.findByRole('table', { name: 'Compilation templates' });
    expect(within(table).getByText('Contracts')).toBeInTheDocument();
    expect(within(table).getByText('Page index')).toBeInTheDocument();
    expect(within(table).getByText('Shared with the workspace')).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('creates a group with a template, its rules and the settings its schema offers', async () => {
    templateAnswers([]);
    const created = answer('post', '/api/v1/compilation-template-groups', group());
    renderPage();

    await userEvent.click(await screen.findByRole('button', { name: 'New template group' }));
    await userEvent.type(screen.getByRole('textbox', { name: /Name/ }), 'Reports');
    await userEvent.click(screen.getByRole('checkbox', { name: 'Tree (per document)' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Global rules' }), 'Ignore appendices.');
    await userEvent.click(screen.getByRole('checkbox', { name: 'Extract claims' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Prompt' }), 'Summarise.');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => {
      expect(created).toHaveLength(1);
    });
    expect(await created[0]?.json()).toEqual({
      name: 'Reports',
      description: null,
      sharingScope: 'private',
      templates: [
        { kind: 'tree', globalRules: 'Ignore appendices.', settings: { claims: true, prompt: 'Summarise.' } },
      ],
    });
  });

  it('edits a group as it is, and deletes one after asking', async () => {
    templateAnswers();
    const replaced = answer('put', '/api/v1/compilation-template-groups/g1', group());
    const deleted = answer('delete', '/api/v1/compilation-template-groups/g1', null, 204);
    renderPage();

    await userEvent.click(await screen.findByRole('button', { name: 'Edit Contracts' }));
    const depth = screen.getByRole('spinbutton', { name: 'Deepest heading level indexed' });
    expect(depth).toHaveValue(3);
    await userEvent.clear(depth);
    await userEvent.type(depth, '5');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(replaced).toHaveLength(1);
    });
    expect(await replaced[0]?.json()).toEqual({
      name: 'Contracts',
      description: null,
      sharingScope: 'workspace',
      templates: [{ kind: 'page_index', globalRules: 'Use British English.', settings: { maxDepth: 5 } }],
    });

    await userEvent.click(await screen.findByRole('button', { name: 'Delete Contracts' }));
    const dialog = await findDialog();
    expect(within(dialog.dialog).getByText('Delete Contracts?')).toBeInTheDocument();
    await userEvent.click(dialog.button('Delete'));
    await waitFor(() => {
      expect(deleted).toHaveLength(1);
    });
  });

  it('offers only the settings a form can edit', () => {
    expect(
      settingsOf({
        properties: {
          a: { type: 'integer' },
          b: { type: 'array' },
          globalRules: { type: 'string' },
          c: { type: 'boolean' },
        },
      }).map(([name]) => name),
    ).toEqual(['a', 'c']);
    expect(settingsOf(null)).toEqual([]);
  });
});
