// A design (design 12, sections 5.8 and 6.3). T13.5 puts the canvas here; until then the page shows the design and, while its draft is empty,
// what a new design offers first: its kind's templates (the "smart empty canvas"), each applied as the draft's first save.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { SparkleRegular } from '@fluentui/react-icons';
import { useEffect } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { useGallery, useSolution } from '@/api/hooks/solutions';
import type { GalleryTemplate } from '@/api/pending';
import { usePreferences } from '@/lib/preferences';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { DesignKindLabel } from '@/ui/DesignKind';
import { Page } from '@/ui/Page';
import { Badge, Button, Card, makeStyles, Subtitle1, Text, tokens } from '@/ui/primitives';
import { StatusBadge } from '@/ui/StatusBadge';
import { ErrorState, Loadable, SkeletonBlock, useDelayed } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({
  sections: { display: 'grid', gap: tokens.spacingVerticalXL },
  cards: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingHorizontalM, gridTemplateColumns: 'repeat(auto-fill, minmax(240px, 1fr))' },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  muted: { color: tokens.colorNeutralForeground3 },
});

export default function DesignPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const { solution = '', design = '' } = useParams();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canBuild = atLeast(workspace.role, 'builder');
  const parent = useSolution(ws, solution);
  const addRecent = usePreferences((s) => s.addRecent);
  const draftKey = key(ws, 'drafts', solution, design);
  const item = useQuery({
    queryKey: key(ws, 'designs', 'item', solution, design),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}', { signal, params: { path: { workspace: ws, solution, design } } })).data!,
  });
  const draft = useQuery({
    queryKey: draftKey,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft', { signal, params: { path: { workspace: ws, solution, design } } })).data!,
  });
  const kind = item.data?.kind;
  const gallery = useGallery(ws, kind);
  const apply = useMutation({
    mutationFn: async (template: GalleryTemplate) => (await api.PUT('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft', {
      params: { path: { workspace: ws, solution, design } }, body: { baseHash: draft.data!.documentHash, document: { ...template.document, kind: draft.data!.kind } },
    })).data!,
    onSuccess: (_saved, template) => {
      notify.success(t('design.applied', { name: template.name }));
      void client.invalidateQueries({ queryKey: draftKey });
    },
    onError: (e) => notify.error(e),
  });
  const skeleton = useDelayed(item.isPending);
  const name = item.data?.name;
  useEffect(() => {
    if (name) addRecent({ id: `designs:${solution}/${design}`, title: name, href: `/w/${ws}/solutions/${solution}/designs/${design}`, kind: 'designs' });
  }, [addRecent, design, name, solution, ws]);

  if (item.isError) return <Page title={t('area.solutions.title')}><ErrorState error={item.error} onRetry={() => void item.refetch()} /></Page>;
  if (!item.data) return skeleton ? <SkeletonBlock lines={6} label={t('app.loading')} /> : null;
  const empty = draft.data !== undefined && draft.data.document.nodes.length === 0;

  return (
    <Page title={item.data.name}
      breadcrumbs={[{ label: t('area.solutions.title'), to: `/w/${ws}/solutions` }, { label: parent.data?.name ?? solution, to: `/w/${ws}/solutions/${solution}` }]}
      state={<>
        <DesignKindLabel kind={item.data.kind} />
        {item.data.latestVersion === undefined ? <StatusBadge status="draft" /> : <Badge appearance="tint" color="brand">{t('solution.published', { version: item.data.latestVersion })}</Badge>}
      </>}>
      <div className={styles.sections}>
        <Loadable query={draft} loadingLabel={t('app.loading')}>
          {(d) => <Text className={styles.muted}>{t('design.summary', { count: d.document.nodes.length, revision: d.revision })}</Text>}
        </Loadable>
        {empty && canBuild && (
          <section aria-labelledby="templates-heading" className={styles.sections}>
            <div>
              <Subtitle1 as="h2" id="templates-heading">{t('design.startTitle')}</Subtitle1>
              <Text block className={styles.muted}>{t('design.startIntro')}</Text>
            </div>
            <Loadable query={gallery} loadingLabel={t('design.startTitle')}>
              {(page) => (
                <ul className={styles.cards} aria-label={t('design.templates')}>
                  {page.items.map((tpl) => (
                    <li key={tpl.id}>
                      <Card className={styles.card}>
                        <Text weight="semibold">{tpl.name}</Text>
                        <Text size={200} className={styles.muted}>{tpl.description}</Text>
                        <span>
                          <Button icon={<SparkleRegular />} disabled={apply.isPending} onClick={() => apply.mutate(tpl)} aria-label={t('design.useNamed', { name: tpl.name })}>
                            {t('design.use')}
                          </Button>
                        </span>
                      </Card>
                    </li>
                  ))}
                </ul>
              )}
            </Loadable>
          </section>
        )}
      </div>
    </Page>
  );
}
