import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { useSessionStore } from '@/api/client';
import type { SkillSpace } from '@/api/skills';
import { SkillSpaceSelector } from '@/canvas/panels';
import { answer, signedIn } from '@/test/api';
import { renderRoutes } from '@/test/render';

import { SkillSpacesPage } from './SkillSpacesPage';

function space(change: Partial<SkillSpace> = {}): SkillSpace {
  return {
    id: 'space-1',
    name: 'Team skills',
    folderId: 'folder-1',
    skillCount: 2,
    createdAt: '2026-12-07T09:00:00Z',
    updatedAt: '2026-12-07T09:00:00Z',
    description: null,
    indexedAt: '2026-12-07T09:00:00Z',
    issues: [{ path: 'logo.png', message: 'Not a resource.' }],
    ...change,
  };
}

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
});

describe('SkillSpacesPageTests', () => {
  it('lists the spaces, shows a space s skills and the files not taken, and indexes it again', async () => {
    signedIn();
    answer('get', '/api/v1/skill-spaces', [space()]);
    answer('get', '/api/v1/files', { folder: null, breadcrumbs: [], folders: [], files: [] });
    answer('get', '/api/v1/skill-spaces/space-1/skills', [
      {
        spaceId: 'space-1',
        name: 'pdf-forms',
        description: 'Fills PDF forms.',
        folder: 'pdf-forms',
        resources: ['reference.md'],
        scripts: ['fill.py'],
        license: null,
        compatibility: null,
        instructions: null,
      },
    ]);
    const reindexed = answer('post', '/api/v1/skill-spaces/space-1:reindex', space());
    renderRoutes([{ path: '/skill-spaces', element: <SkillSpacesPage /> }], '/skill-spaces');

    await userEvent.click(await screen.findByRole('button', { name: 'Team skills' }));

    expect(await screen.findByText('pdf-forms')).toBeDefined();
    expect(screen.getByText('logo.png: Not a resource.')).toBeDefined();
    await userEvent.click(screen.getByRole('button', { name: 'Index Team skills again' }));
    await waitFor(() => {
      expect(reindexed).toHaveLength(1);
    });
  });

  it('searches the skills and lists the hits', async () => {
    signedIn();
    answer('get', '/api/v1/skill-spaces', []);
    answer('get', '/api/v1/files', { folder: null, breadcrumbs: [], folders: [], files: [] });
    answer('get', '/api/v1/skills/search', [
      { spaceId: 'space-1', spaceName: 'Team skills', name: 'pdf-forms', description: 'Fills PDF forms.', score: 4 },
    ]);
    renderRoutes([{ path: '/skill-spaces', element: <SkillSpacesPage /> }], '/skill-spaces');

    await userEvent.type(await screen.findByRole('textbox', { name: 'Search the skills' }), 'pdf');
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));

    expect(await screen.findByText('pdf-forms (Team skills): Fills PDF forms.')).toBeDefined();
    expect(screen.getByText('There is no skill space yet.')).toBeDefined();
  });
});

describe('SkillSpaceSelectorTests', () => {
  it('ticks the spaces of an Agent node and says when a ticked one is gone', async () => {
    signedIn();
    answer('get', '/api/v1/skill-spaces', [space()]);
    const onChange = vi.fn();
    renderRoutes([{ path: '/', element: <SkillSpaceSelector value={['gone']} onChange={onChange} /> }], '/');

    await userEvent.click(await screen.findByRole('checkbox', { name: 'Team skills (skills: 2)' }));

    expect(onChange).toHaveBeenCalledWith(['gone', 'space-1']);
    expect(screen.getByText(/no longer in the workspace/)).toBeDefined();
  });

  it('says when the workspace has no skill space', async () => {
    signedIn();
    answer('get', '/api/v1/skill-spaces', []);
    renderRoutes([{ path: '/', element: <SkillSpaceSelector value={undefined} onChange={vi.fn()} /> }], '/');

    expect(await screen.findByText(/has no skill space yet/)).toBeDefined();
  });
});
