import { Button, Switch, Text, makeStyles, tokens } from '@fluentui/react-components';
import { useTranslation } from 'react-i18next';
import { NavLink, Outlet, isRouteErrorResponse, useNavigate, useRouteError } from 'react-router';

import { messageOf, useSession, useSignOut } from '@/api/hooks';
// From its own module: the components' index brings forms that only the lazily loaded pages use.
import { ErrorState } from '@/components/ErrorState';
import { WorkspaceSwitcher } from '@/features/settings/WorkspaceSwitcher';

import { useTheme } from './theme';
import type { FeatureFlags } from './router';

const useStyles = makeStyles({
  shell: { display: 'grid', gridTemplateColumns: '220px 1fr', minHeight: '100vh' },
  nav: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    padding: tokens.spacingHorizontalL,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  content: { minWidth: 0 },
});

/** The frame of every signed-in page: the navigation, the workspace switcher, the theme and sign-out. */
export function AppShell({ flags }: { readonly flags: FeatureFlags }) {
  const { t } = useTranslation('common');
  const styles = useStyles();
  const navigate = useNavigate();
  const session = useSession();
  const signOut = useSignOut();
  const { dark, setDark } = useTheme();

  return (
    <div className={styles.shell}>
      <nav className={styles.nav} aria-label={t('nav.label')}>
        <Text weight="semibold">{t('app.name')}</Text>
        <WorkspaceSwitcher />
        <NavLink to="/">{t('nav.home')}</NavLink>
        <NavLink to="/datasets">{t('nav.datasets')}</NavLink>
        <NavLink to="/files">{t('nav.files')}</NavLink>
        <NavLink to="/chat">{t('nav.chat')}</NavLink>
        <NavLink to="/search-apps">{t('nav.search')}</NavLink>
        <NavLink to="/agents">{t('nav.agents')}</NavLink>
        <NavLink to="/memories">{t('nav.memories')}</NavLink>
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
      <div className={styles.content}>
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
  return <ErrorState title={t('error.title')} message={missing ? t('error.notFound') : messageOf(error)} />;
}
