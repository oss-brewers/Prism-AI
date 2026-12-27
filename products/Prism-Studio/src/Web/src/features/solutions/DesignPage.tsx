// A design opens its canvas (design 12, sections 6.3 and 6.4). The page loads the draft, the kind's node catalogue, the workspace's
// capabilities and the kind's templates; it takes the draft's lock on open, renews it every minute and gives it back on leaving; a draft
// another person holds opens read-only with their name. The editor saves itself through PUT …/draft, and tests, compares versions and
// publishes through the design's service.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { useDesigns, useGallery, useModels, useSolution } from '@/api/hooks/solutions';
import { isApiError } from '@/api/problems';
import { asDesign } from '@/api/designs';
import { fromServer } from '@/canvas/catalogue';
import { CanvasEditor } from '@/canvas/CanvasEditor';
import type { CanvasDocument } from '@/canvas/document';
import { designService } from '@/canvas/services';
import { usePreferences } from '@/lib/preferences';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { DesignKindLabel } from '@/ui/DesignKind';
import { Page, PageHeader } from '@/ui/Page';
import { makeStyles } from '@/ui/primitives';
import { StatusBadge } from '@/ui/StatusBadge';
import { ErrorState, SkeletonBlock, useDelayed } from '@/ui/States';

export const lockRenewMs = 60_000;

const useStyles = makeStyles({
  root: { display: 'grid', gridTemplateRows: '1fr', height: '100%', minHeight: 0 },
});

/** The draft's lock: mine, or held by someone else (by name). */
function useLock(workspace: string, solution: string, design: string, enabled: boolean): string | undefined {
  const [heldBy, setHeldBy] = useState<string | undefined>(undefined);
  useEffect(() => {
    if (!enabled) return undefined;
    const path = { workspace, solution, design };
    let live = true;
    const take = async () => {
      try {
        const lock = (await api.POST('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:lock', { params: { path }, body: {} })).data;
        if (live) setHeldBy(lock && !lock.mine ? lock.holder.name : undefined);
      } catch (error) {
        if (live && isApiError(error, 'studio.design.locked')) setHeldBy(String(error.problem.details?.holder ?? error.problem.extensions?.holder ?? ''));
      }
    };
    void take();
    const timer = setInterval(() => void take(), lockRenewMs);
    const release = () => void api.POST('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:unlock', { params: { path } }).catch(() => undefined);
    window.addEventListener('pagehide', release);
    return () => {
      live = false;
      clearInterval(timer);
      window.removeEventListener('pagehide', release);
      release();
    };
  }, [design, enabled, solution, workspace]);
  return heldBy;
}

export default function DesignPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const { solution = '', design = '' } = useParams();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canBuild = atLeast(workspace.role, 'builder');
  const parent = useSolution(ws, solution);
  const siblings = useDesigns(ws, solution);
  const addRecent = usePreferences((s) => s.addRecent);
  const item = useQuery({
    queryKey: key(ws, 'designs', 'item', solution, design),
    queryFn: async ({ signal }) => asDesign((await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}', { signal, params: { path: { workspace: ws, solution, design } } })).data!),
  });
  const draft = useQuery({
    queryKey: key(ws, 'drafts', solution, design),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft', { signal, params: { path: { workspace: ws, solution, design } } })).data!,
    staleTime: Infinity,
    refetchOnWindowFocus: false,
  });
  const kind = item.data?.kind;
  const catalogue = useQuery({
    queryKey: key(ws, 'catalog', 'nodes', kind ?? ''),
    enabled: kind !== undefined,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/catalog/nodes', { signal, params: { path: { workspace: ws }, query: { kind: kind! } } })).data!,
  });
  const gallery = useGallery(ws, kind);
  const models = useModels(ws);
  const service = useMemo(() => designService(ws, solution, design), [ws, solution, design]);
  const heldBy = useLock(ws, solution, design, canBuild && draft.data !== undefined);
  const capabilityMap = catalogue.data?.capabilities;
  const capabilities = useMemo(() => Object.entries(capabilityMap ?? {}).filter(([, v]) => v === true).map(([k]) => k), [capabilityMap]);
  const siblingItems = siblings.data?.items;
  const designs = useMemo(() => (siblingItems ?? []).filter((d) => d.slug !== design).map((d) => ({ slug: d.slug, name: d.name, kind: d.kind })), [siblingItems, design]);
  const skeleton = useDelayed(item.isPending || draft.isPending || catalogue.isPending);
  const name = item.data?.name;
  useEffect(() => {
    if (name) addRecent({ id: `designs:${solution}/${design}`, title: name, href: `/w/${ws}/solutions/${solution}/designs/${design}`, kind: 'designs' });
  }, [addRecent, design, name, solution, ws]);

  const failed = item.error ?? draft.error ?? catalogue.error;
  if (failed) return <Page title={t('area.solutions.title')}><ErrorState error={failed} onRetry={() => { void item.refetch(); void draft.refetch(); void catalogue.refetch(); }} /></Page>;
  if (!item.data || !draft.data || !catalogue.data) return skeleton ? <SkeletonBlock lines={8} label={t('app.loading')} /> : null;

  const crumbs = [{ label: t('area.solutions.title'), to: `/w/${ws}/solutions` }, { label: parent.data?.name ?? solution, to: `/w/${ws}/solutions/${solution}` }];
  return (
    <div className={styles.root}>
      <CanvasEditor
        key={`${solution}/${design}`}
        document={draft.data.document as unknown as CanvasDocument}
        baseHash={draft.data.documentHash}
        descriptors={fromServer(catalogue.data.nodes)}
        categories={catalogue.data.categories}
        capabilities={capabilities}
        designs={designs}
        storageKey={`${ws}/${solution}/${design}`}
        templates={gallery.data?.items ?? []}
        heldBy={heldBy}
        viewOnly={!canBuild}
        service={service}
        activeVersion={item.data.activeVersion}
        models={models.data?.items}
        onPublished={() => {
          void client.invalidateQueries({ queryKey: key(ws, 'designs') });
          void client.invalidateQueries({ queryKey: key(ws, 'apps') });
        }}
        save={async (document, baseHash) => {
          const saved = (await api.PUT('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft', {
            params: { path: { workspace: ws, solution, design } }, body: { baseHash, document: document as never },
          })).data!;
          void client.invalidateQueries({ queryKey: key(ws, 'designs', 'list', solution) });
          return { documentHash: saved.documentHash, revision: Number(saved.revision) };
        }}
        header={({ status, label }) => (
          <PageHeader title={item.data.name} breadcrumbs={crumbs}
            state={<><DesignKindLabel kind={item.data.kind} /><StatusBadge status={status} label={label} /></>} />
        )}
      />
    </div>
  );
}
