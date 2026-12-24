import { Button, Switch, Text, makeStyles, mergeClasses, tokens } from '@fluentui/react-components';
import { NavigationRegular } from '@fluentui/react-icons';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { NavLink, Outlet, isRouteErrorResponse, useLocation, useNavigate, useRouteError } from 'react-router';

import { useSession, useSignOut } from '@/api/hooks';
// From its own module: the components' index brings forms that only the lazily loaded pages use.
import { ErrorState } from '@/components/ErrorState';
import { WorkspaceSwitcher } from '@/features/settings/WorkspaceSwitcher';
import { applyProfile } from '@/i18n/i18n';

import { useTheme } from './theme';
import type { FeatureFlags } from './router';

/** Below this width the navigation folds away behind a menu button, so that chat and search keep the screen (NFR-UX-003). */
const narrow = '@media (max-width: 640px)';

const useStyles = makeStyles({
  shell: {
    display: 'grid',
    gridTemplateColumns: '220px 1fr',
    minHeight: '100vh',
    [narrow]: { gridTemplateColumns: '1fr', gridTemplateRows: 'auto 1fr' },
  },
  nav: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    padding: tokens.spacingHorizontalL,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  folded: { [narrow]: { display: 'none' } },
  menu: {
    display: 'none',
    [narrow]: {
      display: 'flex',
      alignItems: 'center',
      columnGap: tokens.spacingHorizontalS,
      padding: tokens.spacingHorizontalS,
    },
  },
  content: { minWidth: 0 },
  skip: {
    position: 'absolute',
    insetInlineStart: tokens.spacingHorizontalS,
    top: '-100px',
    zIndex: 1,
    padding: tokens.spacingHorizontalS,
    backgroundColor: tokens.colorNeutralBackground1,
    ':focus': { top: tokens.spacingVerticalS },
  },
});

/** The frame of every signed-in page: the navigation, the workspace switcher, the theme and sign-out. */
export function AppShell({ flags }: { readonly flags: FeatureFlags }) {
  const { t } = useTranslation('common');
  const styles = useStyles();
  const navigate = useNavigate();
  const session = useSession();
  const signOut = useSignOut();
  const { dark, setDark } = useTheme();
  const { pathname } = useLocation();

  // A page opened from the menu on a narrow screen folds it again, so that the page is in view. The menu is open on the
  // page it was opened on only, so it is folded in the very render that shows the next page, not one render later.
  const [menuOpenOn, setMenuOpenOn] = useState<string | null>(null);
  if (menuOpenOn !== null && menuOpenOn !== pathname) {
    // Forgotten as soon as another page shows, so that coming back to the first page does not open it again.
    setMenuOpenOn(null);
  }
  const menuOpen = menuOpenOn === pathname;
  const locale = session.data?.locale;
  const timeZone = session.data?.timeZone;

  // The language, region and time zone of the profile (FR-ADM-013): read with the session, and again once it changes.
  useEffect(() => {
    if (locale !== undefined && timeZone !== undefined) {
      void applyProfile({ locale, timeZone });
    }
  }, [locale, timeZone]);

  return (
    <div className={styles.shell}>
      <a className={styles.skip} href="#content">
        {t('skipToContent')}
      </a>
      <div className={styles.menu}>
        <Button
          icon={<NavigationRegular />}
          aria-expanded={menuOpen}
          aria-controls="navigation"
          onClick={() => {
            setMenuOpenOn(menuOpen ? null : pathname);
          }}
        >
          {t('nav.menu')}
        </Button>
        <Text weight="semibold">{t('app.name')}</Text>
      </div>
      <nav
        id="navigation"
        className={mergeClasses(styles.nav, menuOpen ? undefined : styles.folded)}
        aria-label={t('nav.label')}
      >
        <Text weight="semibold">{t('app.name')}</Text>
        <WorkspaceSwitcher />
        <NavLink to="/">{t('nav.home')}</NavLink>
        <NavLink to="/datasets">{t('nav.datasets')}</NavLink>
        <NavLink to="/files">{t('nav.files')}</NavLink>
        <NavLink to="/chat">{t('nav.chat')}</NavLink>
        <NavLink to="/search-apps">{t('nav.search')}</NavLink>
        <NavLink to="/agents">{t('nav.agents')}</NavLink>
        <NavLink to="/memories">{t('nav.memories')}</NavLink>
        <NavLink to="/skill-spaces">{t('nav.skills')}</NavLink>
        <NavLink to="/data-sources">{t('nav.dataSources')}</NavLink>
        <NavLink to="/channels">{t('nav.channels')}</NavLink>
        <NavLink to="/profile">{t('nav.profile')}</NavLink>
        <NavLink to="/members">{t('nav.members')}</NavLink>
        <NavLink to="/api-keys">{t('nav.apiKeys')}</NavLink>
        <NavLink to="/settings/models">{t('nav.models')}</NavLink>
        <NavLink to="/settings/mcp">{t('nav.mcp')}</NavLink>
        <NavLink to="/settings/credentials">{t('nav.credentials')}</NavLink>
        <NavLink to="/settings/usage">{t('nav.usage')}</NavLink>
        <NavLink to="/settings/data">{t('nav.data')}</NavLink>
        {flags.administration && session.data?.isPlatformAdmin ? (
          <>
            <NavLink to="/admin" end>
              {t('nav.administration')}
            </NavLink>
            <NavLink to="/admin/status">{t('nav.status')}</NavLink>
            <NavLink to="/admin/quotas">{t('nav.quotas')}</NavLink>
          </>
        ) : null}
        <Switch
          label={t('nav.theme')}
          checked={dark}
          onChange={(_, data) => {
            setDark(data.checked);
          }}
        />
        <Button
          onClick={() => {
            signOut.mutate(undefined, { onSuccess: () => void navigate('/sign-in') });
          }}
        >
          {t('nav.signOut')}
        </Button>
      </nav>
      <div id="content" tabIndex={-1} className={styles.content}>
        <Outlet />
      </div>
    </div>
  );
}

/** The page of a route that failed to load, or of an address that has no page. */
export function RouteError({ notFound = false }: { readonly notFound?: boolean }) {
  const { t } = useTranslation('common');
  const error = useRouteError();
  const missing = notFound || (isRouteErrorResponse(error) && error.status === 404);
  return missing ? (
    <ErrorState title={t('error.title')} message={t('error.notFound')} />
  ) : (
    <ErrorState title={t('error.title')} error={error} />
  );
}
