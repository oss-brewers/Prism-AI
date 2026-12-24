import { Title2, makeStyles, tokens } from '@fluentui/react-components';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { NavLink } from 'react-router';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  tabs: { display: 'flex', flexWrap: 'wrap', columnGap: tokens.spacingHorizontalL, rowGap: tokens.spacingVerticalS },
  section: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  row: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'flex-end',
    columnGap: tokens.spacingHorizontalM,
    rowGap: tokens.spacingVerticalS,
  },
  actions: {
    display: 'flex',
    flexWrap: 'wrap',
    columnGap: tokens.spacingHorizontalS,
    rowGap: tokens.spacingVerticalXS,
  },
  form: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM, maxWidth: '480px' },
  code: { fontFamily: tokens.fontFamilyMonospace, whiteSpace: 'pre-wrap', wordBreak: 'break-word' },
});

/** The shared styles of the administration pages. */
export const useAdminStyles = useStyles;

const pages = [
  ['/admin/settings', 'settings'],
  ['/admin/users', 'users'],
  ['/admin/workspaces', 'workspaces'],
  ['/admin/status', 'status'],
  ['/admin/plugins', 'plugins'],
  ['/admin/sandbox', 'sandbox'],
  ['/admin/jobs', 'jobs'],
  ['/admin/audit', 'audit'],
  ['/admin/quotas', 'quotas'],
  ['/admin/provisioning', 'provisioning'],
] as const;

/** An administration page: its heading, and the links to the other administration pages. */
export function AdminPage({ title, children }: { readonly title: string; readonly children: ReactNode }) {
  const { t } = useTranslation('admin');
  const styles = useStyles();
  return (
    <main className={styles.page}>
      <Title2 as="h1">{title}</Title2>
      <nav className={styles.tabs} aria-label={t('nav.label')}>
        {pages.map(([path, key]) => (
          <NavLink key={path} to={path} end>
            {t(`nav.${key}`)}
          </NavLink>
        ))}
      </nav>
      {children}
    </main>
  );
}
