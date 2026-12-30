// The guards of L10, section 9. A guard that fails for permission renders "You don't have access to this", never a blank; an area that needs
// a wider screen says so and links to the same page (design 12, section 4.2); without the capability `context`, the Context area does not
// exist, and its chunk is never requested. A workspace whose policy asks for a second factor refuses a session opened without one on every
// route: the workspace's guard then shows what to do, with the way to the account, where one is set up.
import { useQueryClient } from '@tanstack/react-query';
import { LockClosedRegular, DesktopRegular, DocumentDismissRegular } from '@fluentui/react-icons';
import { lazy, Suspense, useEffect, useRef, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, Navigate, Outlet, useLocation, useParams } from 'react-router';
import { key, leaveWorkspace } from '@/api/keys';
import { isApiError } from '@/api/problems';
import { loadAreaTexts } from '@/i18n/i18n';
import { usePreferences } from '@/lib/preferences';
import { secondFactorRequired } from '@/lib/session';
import { breakpoints, useMinWidth } from '@/ui/media';
import { Button } from '@/ui/primitives';
import { EmptyState, ErrorState, SkeletonBlock, useDelayed } from '@/ui/States';
import { canUse, type Area } from './areas';
import { MeContext, useCapabilities, useMe, useSignedIn, useWorkspace, useWorkspaces, WorkspaceContext } from './session';

// The screen of a workspace that asks for a second factor, with its words, arrives only when a workspace refuses (L10, section 13).
const SecondFactorNeeded = lazy(() => Promise.all([import('./SecondFactorNeeded'), loadAreaTexts()]).then(([m]) => m));

export function signInPath(location: { pathname: string; search: string }): string {
  return `/sign-in?return=${encodeURIComponent(location.pathname + location.search)}`;
}

export function RequireSession() {
  const { t } = useTranslation();
  const me = useMe();
  const location = useLocation();
  const skeleton = useDelayed(me.isPending);
  if (me.isPending) return skeleton ? <SkeletonBlock lines={4} label={t('app.loading')} /> : null;
  if (me.isError) {
    if (isApiError(me.error, 'studio.auth.required') || isApiError(me.error, 'studio.auth.mfa_required')) {
      return <Navigate to={signInPath(location)} replace />;
    }
    return <ErrorState error={me.error} onRetry={() => void me.refetch()} />;
  }
  return (
    <MeContext.Provider value={me.data}>
      <Outlet />
    </MeContext.Provider>
  );
}

/** `/`: the last workspace, else the only one; otherwise the list to choose from or create one (design 12, section 6.1). */
export function ChooseWorkspace() {
  const me = useSignedIn();
  const last = usePreferences((s) => s.lastWorkspace);
  const target = me.workspaces.find((w) => w.slug === last) ?? (me.workspaces.length === 1 ? me.workspaces[0] : undefined);
  return <Navigate to={target ? `/w/${target.slug}` : '/workspaces'} replace />;
}

export function RequireWorkspace() {
  const { t } = useTranslation();
  const { workspace = '' } = useParams();
  const me = useSignedIn();
  const workspaces = useWorkspaces();
  const client = useQueryClient();
  const setLast = usePreferences((s) => s.setLastWorkspace);
  const previous = useRef<string | undefined>(undefined);
  const membership = me.workspaces.find((w) => w.slug === workspace);
  // The workspace's first read, which the shell makes too: its refusal for the lack of a second factor is the workspace's.
  const first = useCapabilities(workspace, membership !== undefined);

  useEffect(() => {
    if (!membership) return;
    leaveWorkspace(client, previous.current, workspace);
    previous.current = workspace;
    setLast(workspace);
  }, [client, membership, setLast, workspace]);

  // The policy may come to ask for a second factor while the person works: the first read that is refused for it asks the guard's again.
  useEffect(() => client.getQueryCache().subscribe((e) => {
    const guard = key(workspace, 'catalog', 'capabilities');
    if (e.type === 'updated' && e.action.type === 'error' && e.query.queryKey[0] === workspace && isApiError(e.action.error, secondFactorRequired)
      && client.getQueryState(guard)?.status === 'success') void client.invalidateQueries({ queryKey: guard });
  }), [client, workspace]);

  if (!membership) {
    return (
      <EmptyState icon={LockClosedRegular} title={t('guard.noWorkspaceAccess')} body={t('guard.noWorkspaceAccessBody')}
        action={<Link to="/">{t('guard.chooseWorkspace')}</Link>} />
    );
  }
  if (isApiError(first.error, secondFactorRequired)) {
    return <Suspense fallback={null}><SecondFactorNeeded workspace={membership.name} busy={first.isFetching} onRetry={() => void first.refetch()} /></Suspense>;
  }
  const state = workspaces.data?.find((w) => w.slug === workspace)?.state;
  return (
    <WorkspaceContext.Provider value={{ slug: membership.slug, name: membership.name, role: membership.role, ...(state ? { state } : {}) }}>
      <Outlet />
    </WorkspaceContext.Provider>
  );
}

/** Account and Admin are outside a workspace; the shell still offers the last one's navigation. */
export function LastWorkspace() {
  const me = useSignedIn();
  const last = usePreferences((s) => s.lastWorkspace);
  const m = me.workspaces.find((w) => w.slug === last) ?? me.workspaces[0];
  return (
    <WorkspaceContext.Provider value={m ? { slug: m.slug, name: m.name, role: m.role } : null}>
      <Outlet />
    </WorkspaceContext.Provider>
  );
}

export function NoAccess() {
  const { t } = useTranslation();
  const workspace = useWorkspace();
  return (
    <EmptyState icon={LockClosedRegular} title={t('guard.noAccess')} body={t('guard.noAccessBody')}
      action={<Link to={workspace ? `/w/${workspace.slug}` : '/'}>{t('guard.goHome')}</Link>} />
  );
}

export function NotFound() {
  const { t } = useTranslation();
  const workspace = useWorkspace();
  useEffect(() => { document.title = t('page.documentTitle', { title: t('guard.notFound') }); }, [t]);
  return (
    <EmptyState icon={DocumentDismissRegular} title={t('guard.notFound')} body={t('guard.notFoundBody')}
      action={<Link to={workspace ? `/w/${workspace.slug}` : '/'}>{t('guard.goHome')}</Link>} />
  );
}

function NeedsWiderScreen() {
  const { t } = useTranslation();
  const location = useLocation();
  return (
    <EmptyState icon={DesktopRegular} title={t('guard.wider')} body={t('guard.widerBody')}
      action={<Button onClick={() => void navigator.clipboard?.writeText(window.location.origin + location.pathname + location.search)}>{t('guard.copyLink')}</Button>} />
  );
}

/** The area's role, capability and screen width. */
export function RequireArea({ area, children }: { area: Area; children: ReactNode }) {
  const me = useSignedIn();
  const workspace = useWorkspace();
  const wideEnough = useMinWidth(breakpoints.narrow);
  const needsCapabilities = area.capability !== undefined && workspace !== null;
  const capabilities = useCapabilities(workspace?.slug ?? '-', needsCapabilities);
  if (needsCapabilities && capabilities.isPending) return null;
  const allowed = canUse(area, { role: workspace?.role, capabilities: capabilities.data, isOperator: me.isOperator === true });
  if (!allowed) return area.capability !== undefined && capabilities.data?.[area.capability] !== true ? <NotFound /> : <NoAccess />;
  if (!area.narrow && !wideEnough) return <NeedsWiderScreen />;
  return <>{children}</>;
}
