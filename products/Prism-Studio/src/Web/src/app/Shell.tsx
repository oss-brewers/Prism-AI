// The shell with its data (design 12, section 4.1; L10, sections 8 and 9): the navigation the person may use, their workspaces and the
// current one's state, the inbox's count, the person's notifications behind the bell, the banners, the account menu with theme and density,
// the global commands, the palette and `?`.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowSwapRegular, KeyboardRegular, PersonRegular, SignOutRegular } from '@fluentui/react-icons';
import { lazy, Suspense } from 'react';
import { useTranslation } from 'react-i18next';
import { Outlet, useLocation, useNavigate } from 'react-router';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { notificationsQuery } from '@/api/notifications';
import type { Workspace } from '@/api/pending';
import { loadAreaTexts } from '@/i18n/i18n';
import { usePreferences, type Density, type ThemeChoice } from '@/lib/preferences';
import { AppShell, type NavItem, type WorkspaceOption } from '@/ui/AppShell';
import type { PaletteEntry } from '@/ui/CommandPalette';
import { asStatus } from '@/ui/StatusBadge';
import { useNotify } from '@/ui/Toaster';
import { areaOfPath, areas, canUse, hrefOf } from './areas';
import { Banners } from './Banners';
import { availableCommands, useCommands, usePaletteState, type Command } from './commands';
import { useCapabilities, useSignedIn, useWorkspace, useWorkspaces } from './session';

export const paletteShortcut = '$mod+k';

// The palette and the shortcuts dialog load when first opened, so that the shell's chunk keeps to its budget (L10, section 13). The palette
// comes with the workspace's search and the words for what it finds, which are the areas' texts.
const WorkspacePalette = lazy(() => Promise.all([import('./WorkspacePalette'), loadAreaTexts()]).then(([m]) => ({ default: m.WorkspacePalette })));
const ShortcutsDialog = lazy(() => import('@/ui/ShortcutsDialog').then((m) => ({ default: m.ShortcutsDialog })));
// The bell's panel is the inbox's, and says its words with the areas' texts: both arrive when the bell first opens.
const NotificationsPanel = lazy(() => Promise.all([import('@/features/inbox/NotificationsPanel'), loadAreaTexts()]).then(([m]) => m));
export const inboxIntervalMs = 30_000;

const themeChoices: readonly ThemeChoice[] = ['system', 'light', 'dark', 'high-contrast'];
const themeText = { system: 'theme.system', light: 'theme.light', dark: 'theme.dark', 'high-contrast': 'theme.highContrast' } as const;
const densityText = { comfortable: 'density.comfortable', compact: 'density.compact' } as const;

function PaletteHost() {
  const open = usePaletteState((s) => s.palette);
  const setOpen = usePaletteState((s) => s.setPalette);
  const recent = usePreferences((s) => s.recent);
  const addRecent = usePreferences((s) => s.addRecent);
  const navigate = useNavigate();
  const workspace = useWorkspace();
  if (!open) return null;
  const go = (href: string, item?: { id: string; title: string; kind: string }) => {
    if (item) addRecent({ ...item, href });
    void navigate(href);
  };
  const actions: PaletteEntry[] = availableCommands().filter((c) => c.palette !== false).map((c) => ({
    id: c.id, title: c.title, ...(c.keywords ? { keywords: c.keywords } : {}), ...(c.shortcut ? { shortcut: c.shortcut } : {}), run: c.run,
  }));
  const recentEntries: PaletteEntry[] = recent.map((r) => ({ id: r.id, title: r.title, run: () => go(r.href, r) }));
  return (
    <Suspense fallback={null}>
      <WorkspacePalette workspace={workspace?.slug ?? null} actions={actions} recent={recentEntries} onOpen={go} onClose={() => setOpen(false)} />
    </Suspense>
  );
}

function ShortcutsHost() {
  const open = usePaletteState((s) => s.shortcuts);
  const setOpen = usePaletteState((s) => s.setShortcuts);
  if (!open) return null;
  const shortcuts = availableCommands().filter((c): c is Command & { shortcut: string } => c.shortcut !== undefined)
    .map((c) => ({ id: c.id, title: c.title, shortcut: c.shortcut }));
  return (
    <Suspense fallback={null}>
      <ShortcutsDialog open onClose={() => setOpen(false)} shortcuts={shortcuts} />
    </Suspense>
  );
}

export function Shell() {
  const { t } = useTranslation();
  const me = useSignedIn();
  const workspace = useWorkspace();
  const navigate = useNavigate();
  const location = useLocation();
  const client = useQueryClient();
  const notify = useNotify();
  const workspaces = useWorkspaces();
  const capabilities = useCapabilities(workspace?.slug ?? '-', workspace !== null);
  const theme = usePreferences((s) => s.theme);
  const setTheme = usePreferences((s) => s.setTheme);
  const density = usePreferences((s) => s.density);
  const setDensity = usePreferences((s) => s.setDensity);
  const navExpanded = usePreferences((s) => s.navExpanded);
  const setNavExpanded = usePreferences((s) => s.setNavExpanded);
  const setPalette = usePaletteState((s) => s.setPalette);
  const setShortcuts = usePaletteState((s) => s.setShortcuts);

  const inbox = useQuery({
    queryKey: key(workspace?.slug ?? '-', 'inbox', 'count'),
    enabled: workspace !== null,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/inbox', { signal, params: { path: { workspace: workspace!.slug } } })).data?.items.length ?? 0,
    refetchInterval: inboxIntervalMs,
  });

  // A person's notifications are theirs: a key has none, the read is refused, and the bell is left out.
  const notifications = useQuery({
    ...notificationsQuery(workspace?.slug ?? '-'), enabled: workspace !== null,
    refetchInterval: (query) => (query.state.status === 'error' ? false : inboxIntervalMs),
  });

  const access = { role: workspace?.role, capabilities: capabilities.data, isOperator: me.isOperator === true };
  const usable = areas.filter((a) => a.inNav && canUse(a, access) && (!a.inWorkspace || workspace !== null));
  const nav: NavItem[] = usable.map((a) => ({
    id: a.id, label: t(a.title), href: hrefOf(a, workspace?.slug), icon: a.icon, iconCurrent: a.iconCurrent,
    ...(a.id === 'inbox' && inbox.data !== undefined ? { count: inbox.data } : {}), ...(a.foot ? { foot: true } : {}),
  }));

  const options: WorkspaceOption[] = (workspaces.data ?? me.workspaces).map((w) => {
    const raw = 'state' in w ? (w as Workspace).state : undefined;
    const state = raw === undefined || raw === 'active' ? undefined : asStatus(raw);
    return { slug: w.slug, name: w.name, ...(state ? { state } : {}) };
  });
  const current = options.find((o) => o.slug === workspace?.slug);

  const signOut = async () => {
    try {
      await api.POST('/api/v1/auth/sign-out');
      client.clear();
      void navigate('/sign-in');
    } catch (error) {
      notify.error(error);
    }
  };

  // Built on each render; the registry keeps the latest definition of each id (commands.ts).
  const commands: Command[] = [
    { id: 'open-palette', title: t('command.palette'), shortcut: paletteShortcut, group: 'help', palette: false, allowInInput: true, run: () => setPalette(true) },
    { id: 'show-shortcuts', title: t('command.shortcuts'), shortcut: '[Shift]+?', group: 'help', run: () => setShortcuts(true) },
    ...areas.filter((a) => canUse(a, access) && (!a.inWorkspace || workspace !== null)).map((a): Command => ({
      id: `go-${a.id}`, title: t('command.goTo', { area: t(a.title) }), keywords: [t(a.title)], group: 'navigation',
      ...(a.shortcut ? { shortcut: a.shortcut } : {}), run: () => void navigate(hrefOf(a, workspace?.slug)),
    })),
    ...options.filter((o) => o.slug !== workspace?.slug).map((o): Command => ({
      id: `switch-to-${o.slug}`, title: t('command.switchWorkspace', { name: o.name }), group: 'workspace', run: () => void navigate(`/w/${o.slug}`),
    })),
    { id: 'all-workspaces', title: t('shell.workspace.all'), group: 'workspace', run: () => void navigate('/workspaces') },
    ...(me.canCreateWorkspaces ? [{ id: 'create-workspace', title: t('shell.workspace.create'), group: 'workspace', run: () => void navigate('/workspaces/new') } satisfies Command] : []),
    ...themeChoices.map((c): Command => ({ id: `use-theme-${c}`, title: t('command.theme', { theme: t(themeText[c]) }), group: 'view', when: () => theme !== c, run: () => setTheme(c) })),
    { id: 'toggle-density', title: t('command.density', { density: t(densityText[density === 'compact' ? 'comfortable' : 'compact']) }), group: 'view', run: () => setDensity(density === 'compact' ? 'comfortable' : 'compact') },
    { id: 'toggle-navigation', title: navExpanded === false ? t('shell.expandNav') : t('shell.collapseNav'), group: 'view', run: () => setNavExpanded(navExpanded === false) },
    { id: 'sign-out', title: t('shell.signOut'), group: 'help', run: () => void signOut() },
  ];
  useCommands(commands);

  return (
    <>
      <AppShell
        nav={nav}
        current={areaOfPath(location.pathname)}
        workspaces={options}
        workspace={current}
        onSwitchWorkspace={(slug) => void navigate(`/w/${slug}`)}
        onAllWorkspaces={() => void navigate('/workspaces')}
        {...(me.canCreateWorkspaces ? { onCreateWorkspace: () => void navigate('/workspaces/new') } : {})}
        onOpenPalette={() => setPalette(true)}
        paletteShortcut={paletteShortcut}
        {...(workspace !== null && inbox.data !== undefined ? { inbox: { count: inbox.data, href: `/w/${workspace.slug}/inbox` } } : {})}
        {...(workspace !== null && notifications.data !== undefined ? {
          notifications: { unread: notifications.data.unread, panel: (close: () => void) => <NotificationsPanel workspace={workspace.slug} onClose={close} /> },
        } : {})}
        help={[{ id: 'shortcuts', label: t('command.shortcuts'), icon: <KeyboardRegular />, shortcut: '[Shift]+?', onSelect: () => setShortcuts(true) }]}
        account={{
          name: me.name,
          sections: [{
            actions: [
              { id: 'account', label: t('area.account.title'), icon: <PersonRegular />, onSelect: () => void navigate('/me') },
              ...(me.workspaces.length > 1 ? [{ id: 'switch', label: t('shell.workspace.title'), icon: <ArrowSwapRegular />, onSelect: () => setPalette(true) }] : []),
              { id: 'sign-out', label: t('shell.signOut'), icon: <SignOutRegular />, onSelect: () => void signOut() },
            ],
          }],
          choices: [
            { name: 'theme', label: t('theme.label'), value: theme, options: themeChoices.map((c) => ({ value: c, label: t(themeText[c]) })), onChange: (v) => setTheme(v as ThemeChoice) },
            { name: 'density', label: t('density.label'), value: density, options: (['comfortable', 'compact'] as Density[]).map((d) => ({ value: d, label: t(densityText[d]) })), onChange: (v) => setDensity(v as Density) },
          ],
        }}
        banners={<Banners workspace={workspace} />}
      >
        <Outlet />
      </AppShell>
      <PaletteHost />
      <ShortcutsHost />
    </>
  );
}
