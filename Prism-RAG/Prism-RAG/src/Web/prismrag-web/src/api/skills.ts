import type { components } from '@prismrag/client';

import { api, useSessionStore } from './client';
import { useApiMutation, useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type SkillSpace = Schemas['SkillSpaceDto'];
export type Skill = Schemas['SkillDto'];
export type SkillHit = Schemas['SkillHitDto'];

function useWorkspace() {
  return useSessionStore((state) => state.workspace);
}

/** The keys of the skill spaces' server state, by the workspace they are in. */
export const skillKeys = {
  all: (workspace: string | undefined) => ['skill-spaces', workspace ?? 'personal'] as const,
  skills: (workspace: string | undefined, space: string) => [...skillKeys.all(workspace), space, 'skills'] as const,
};

/** The skill spaces of the workspace (FR-TOOL-030). */
export function useSkillSpaces() {
  const workspace = useWorkspace();
  return useApiQuery<SkillSpace[]>(skillKeys.all(workspace), async () => {
    const { data } = await api.GET('/api/v1/skill-spaces');
    return data ?? [];
  });
}

/** The skills a space's last indexing found. */
export function useSkills(space: string | undefined) {
  const workspace = useWorkspace();
  return useApiQuery<Skill[]>(
    skillKeys.skills(workspace, space ?? ''),
    async () => {
      const { data } = await api.GET('/api/v1/skill-spaces/{skillSpaceId}/skills', {
        params: { path: { skillSpaceId: space ?? '' } },
      });
      return data ?? [];
    },
    space !== undefined,
  );
}

/** Makes a skill space over a folder of the file manager, and indexes it. */
export function useCreateSkillSpace() {
  const workspace = useWorkspace();
  return useApiMutation(
    async (request: Schemas['CreateSkillSpaceRequest']) =>
      (await api.POST('/api/v1/skill-spaces', { body: request })).data,
    [skillKeys.all(workspace)],
  );
}

/** Indexes a skill space again, from what its folder holds now. */
export function useReindexSkillSpace() {
  const workspace = useWorkspace();
  return useApiMutation(
    async (space: string) =>
      (await api.POST('/api/v1/skill-spaces/{skillSpaceId}:reindex', { params: { path: { skillSpaceId: space } } }))
        .data,
    [skillKeys.all(workspace)],
  );
}

/** Deletes a skill space; its folder stays in the file manager. */
export function useDeleteSkillSpace() {
  const workspace = useWorkspace();
  return useApiMutation(
    async (space: string) => {
      await api.DELETE('/api/v1/skill-spaces/{skillSpaceId}', { params: { path: { skillSpaceId: space } } });
    },
    [skillKeys.all(workspace)],
  );
}

/** Searches the skills of the workspace's spaces. */
export function useSearchSkills() {
  return useApiMutation(async (query: string) => {
    const { data } = await api.GET('/api/v1/skills/search', { params: { query: { q: query } } });
    return data ?? [];
  }, []);
}
