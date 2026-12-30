// The routes (design 12, section 3; L10, section 9): a data router whose areas are lazy modules, each behind its guards and its own error
// boundary, so that one area's failure keeps the shell. An area's chunk is requested only when the area is rendered: without the capability
// `context`, the Context area's never is.
import { lazy, Suspense, type ComponentType, type LazyExoticComponent } from 'react';
import { useTranslation } from 'react-i18next';
import { Outlet, type RouteObject } from 'react-router';
import { SkeletonBlock, useDelayed } from '@/ui/States';
import { areaById, areas, type AreaId } from './areas';
import { useShortcutBindings } from './commands';
import { ChooseWorkspace, LastWorkspace, NotFound, RequireArea, RequireSession, RequireWorkspace } from './guards';
import { RouteError } from './RouteError';
import { loadAreaTexts } from '@/i18n/i18n';
import { Shell } from './Shell';

/** A lazy module that renders once its code and the areas' texts are both loaded (L10, section 13). */
function area(load: () => Promise<{ default: ComponentType }>): LazyExoticComponent<ComponentType> {
  return lazy(() => Promise.all([load(), loadAreaTexts()]).then(([module]) => module));
}

const modules: Readonly<Record<AreaId | 'auth' | 'workspaces' | 'chat', LazyExoticComponent<ComponentType>>> = {
  home: area(() => import('@/features/home/HomeArea')),
  solutions: area(() => import('@/features/solutions/SolutionsArea')),
  apps: area(() => import('@/features/apps/AppsArea')),
  chat: area(() => import('@/features/chat/ChatArea')),
  inbox: area(() => import('@/features/inbox/InboxArea')),
  runs: area(() => import('@/features/runs/RunsArea')),
  catalogue: area(() => import('@/features/catalogue/CatalogueArea')),
  context: area(() => import('@/features/context/ContextArea')),
  operate: area(() => import('@/features/operate/OperateArea')),
  settings: area(() => import('@/features/settings/SettingsArea')),
  admin: area(() => import('@/features/admin/AdminArea')),
  account: area(() => import('@/features/account/AccountArea')),
  auth: area(() => import('@/features/auth/SignInPage')),
  workspaces: area(() => import('@/features/auth/WorkspacesPage')),
};

function Loading() {
  const { t } = useTranslation();
  const shown = useDelayed(true);
  return shown ? <SkeletonBlock lines={6} label={t('app.loading')} /> : null;
}

function Lazy({ module }: { module: AreaId | 'auth' | 'workspaces' | 'chat' }) {
  const Module = modules[module];
  return (
    <Suspense fallback={<Loading />}>
      <Module />
    </Suspense>
  );
}

/** The pages a person reaches without a session: the first administrator, a new account, and the links of Studio's emails. */
const publicPages = {
  setup: area(() => import('@/features/auth/SetupPage')),
  'sign-up': area(() => import('@/features/auth/SignUpPage')),
  'confirm-email': area(() => import('@/features/auth/ConfirmEmailPage')),
  'reset-password': area(() => import('@/features/auth/ResetPasswordPage')),
  'accept-invitation': area(() => import('@/features/auth/AcceptInvitationPage')),
} as const satisfies Record<string, LazyExoticComponent<ComponentType>>;

const publicRoutes: RouteObject[] = Object.entries(publicPages).map(([path, Page]) => ({
  path,
  element: <Suspense fallback={<Loading />}><Page /></Suspense>,
  errorElement: <RouteError />,
}));

function AreaRoute({ id }: { id: AreaId }) {
  return (
    <RequireArea area={areaById(id)}>
      <Lazy module={id} />
    </RequireArea>
  );
}

/** The root: what every page has, signed in or not. */
function Root() {
  useShortcutBindings();
  return <Outlet />;
}

const workspaceAreas: RouteObject[] = areas
  .filter((a) => a.inWorkspace && a.path !== '')
  .map((a) => ({ path: `${a.path}/*`, element: <AreaRoute id={a.id} />, errorElement: <RouteError /> }));

export const routes: RouteObject[] = [
  {
    path: '/',
    element: <Root />,
    errorElement: <RouteError />,
    children: [
      { path: 'sign-in', element: <Lazy module="auth" />, errorElement: <RouteError /> },
      ...publicRoutes,
      {
        element: <RequireSession />,
        children: [
          { index: true, element: <ChooseWorkspace /> },
          { path: 'workspaces/*', element: <Lazy module="workspaces" />, errorElement: <RouteError /> },
          {
            element: <LastWorkspace />,
            children: [{
              element: <Shell />,
              children: [
                { path: 'me/*', element: <AreaRoute id="account" />, errorElement: <RouteError /> },
                { path: 'admin/*', element: <AreaRoute id="admin" />, errorElement: <RouteError /> },
              ],
            }],
          },
          {
            path: 'w/:workspace',
            element: <RequireWorkspace />,
            children: [{
              element: <Shell />,
              children: [
                { index: true, element: <AreaRoute id="home" />, errorElement: <RouteError /> },
                // An app's chat is its own module, so that the apps area and the chat stay apart (L10, section 2).
                { path: 'apps/:app/chat/*', element: <RequireArea area={areaById('apps')}><Lazy module="chat" /></RequireArea>, errorElement: <RouteError /> },
                ...workspaceAreas,
                { path: '*', element: <NotFound /> },
              ],
            }],
          },
        ],
      },
      { path: '*', element: <NotFound /> },
    ],
  },
];
