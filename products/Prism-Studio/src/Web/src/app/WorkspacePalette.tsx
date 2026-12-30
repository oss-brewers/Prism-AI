// The command palette over a workspace (L10, section 8; design 12, section 5.6): the commands and the recent items the shell gives it, the
// objects of the lists already in the cache, and the workspace's search (`GET /search`), asked by the palette when its query rests. What the
// search finds is listed after what the cache gave, each object once, by its address. A search that fails leaves the cached lists as all
// there is for that query; a server that has no search, or refuses it to this caller, is not asked again while the person stays signed in.
// Loaded with the palette, when it first opens: nothing of it is in the shell's chunk.
import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { key, outsideWorkspace } from '@/api/keys';
import { isApiError } from '@/api/problems';
import { CommandPalette, type PaletteEntry } from '@/ui/CommandPalette';
import { cachedObjects, foundObject, type FoundObject, type SearchHit } from './paletteObjects';

/** The most objects the palette asks the search for: what one group shows. */
export const searchLimit = 30;

/** Whether the server has no search for this caller, remembered with the cache: it is forgotten when the person signs out. */
const noSearchKey = key(outsideWorkspace, 'system', 'no-search');

/** What each kind of found object is called. */
const kindText = {
  solution: 'paletteSearch.kind.solution', design: 'paletteSearch.kind.design', app: 'paletteSearch.kind.app', tool: 'paletteSearch.kind.tool',
  mcp_server: 'paletteSearch.kind.mcp_server', skill: 'paletteSearch.kind.skill', prompt: 'paletteSearch.kind.prompt', run: 'paletteSearch.kind.run',
} as const;

/** The statuses that say the search is not there to ask: an older server (404), a plane without it (501), a caller it is not for (403). */
const notThere = new Set([403, 404, 501]);

export interface WorkspacePaletteProps {
  /** The workspace searched; null outside one, where only commands and recent items are offered. */
  workspace: string | null;
  actions: readonly PaletteEntry[];
  recent: readonly PaletteEntry[];
  /** Opens a found object, which becomes a recent item. */
  onOpen: (href: string, item: { id: string; title: string; kind: string }) => void;
  onClose: () => void;
}

export function WorkspacePalette({ workspace, actions, recent, onOpen, onClose }: WorkspacePaletteProps) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const [noSearch, setNoSearch] = useState(() => client.getQueryData(noSearchKey) === true);
  // The shell's latest way to open an object, kept out of the search's identity: a new one does not start the search again.
  const open = useRef(onOpen);
  useEffect(() => { open.current = onOpen; }, [onOpen]);

  // An object's entry is known by its address, so that one found in the cache and by the search is listed once.
  const entryOf = useCallback((o: FoundObject, subtitle: string | undefined): PaletteEntry => ({
    id: o.href, title: o.title, ...(subtitle ? { subtitle } : {}), run: () => open.current(o.href, { id: o.id, title: o.title, kind: o.kind }),
  }), []);

  const findObjects = (query: string): PaletteEntry[] => (workspace === null || query === '' ? [] : cachedObjects(client, workspace).map((o) => entryOf(o, o.subtitle)));

  /** What a found object is, in words: its kind, what it belongs to, and what it is for. */
  const describe = useCallback((hit: SearchHit): string => {
    const kind = hit.kind in kindText ? t(kindText[hit.kind as keyof typeof kindText]) : hit.kind;
    const what = hit.kind === 'run' ? (hit.app?.name ? t('paletteSearch.runOf', { app: hit.app.name }) : kind)
      : hit.solution?.name ? t('paletteSearch.in', { kind, parent: hit.solution.name }) : kind;
    return hit.description ? `${what} · ${hit.description}` : what;
  }, [t]);

  const find = useCallback(async (query: string, signal: AbortSignal): Promise<PaletteEntry[]> => {
    try {
      const page = (await api.GET('/api/v1/workspaces/{workspace}/search', { signal, params: { path: { workspace: workspace! }, query: { q: query.slice(0, 200), limit: searchLimit } } })).data!;
      return page.items.flatMap((hit) => {
        const found = foundObject(workspace!, hit);
        return found ? [entryOf(found, describe(hit))] : [];
      });
    } catch (error) {
      if (isApiError(error) && notThere.has(error.status)) {
        // Kept for as long as the cache is: the palette may be closed for longer than an unobserved entry is otherwise kept.
        client.setQueryDefaults(noSearchKey, { gcTime: Infinity });
        client.setQueryData(noSearchKey, true);
        setNoSearch(true);
      }
      throw error;
    }
  }, [client, workspace, entryOf, describe]);

  const search = useMemo(() => (workspace === null || noSearch ? undefined : { find, pending: t('paletteSearch.searching') }), [workspace, noSearch, find, t]);

  return <CommandPalette open onClose={onClose} actions={actions} recent={recent} findObjects={findObjects} search={search} />;
}
