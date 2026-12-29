// A page (design 12, section 4.1): its breadcrumb, its title as the page's only h1, its state, one primary action at most and an overflow menu
// of the rest; then the content, which scrolls on its own. The title also names the browser's tab.
import {
  Breadcrumb, BreadcrumbButton, BreadcrumbDivider, BreadcrumbItem, makeStyles, mergeClasses, Title3, tokens,
} from '@fluentui/react-components';
import { Fragment, useEffect, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { ActionMenu, type MenuAction } from './Menus';

const useStyles = makeStyles({
  page: { display: 'flex', flexDirection: 'column', height: '100%', minHeight: 0 },
  header: {
    display: 'grid', gap: tokens.spacingVerticalXS, padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalXXL}`,
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`, backgroundColor: tokens.colorNeutralBackground1,
  },
  titleRow: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalM, flexWrap: 'wrap', minWidth: 0 },
  title: { margin: 0, minWidth: 0, overflowWrap: 'anywhere' },
  grow: { flexGrow: 1 },
  actions: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS },
  body: { flexGrow: 1, minHeight: 0, overflow: 'auto', padding: `${tokens.spacingVerticalL} ${tokens.spacingHorizontalXXL}` },
  flush: { padding: 0 },
});

export interface Crumb {
  label: string;
  to: string;
}

export function Breadcrumbs({ items }: { items: readonly Crumb[] }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  if (items.length === 0) return null;
  return (
    <Breadcrumb aria-label={t('page.breadcrumbs')} size="small">
      {items.map((c, i) => (
        <Fragment key={c.to}>
          {i > 0 && <BreadcrumbDivider />}
          <BreadcrumbItem>
            <BreadcrumbButton as="a" href={c.to} onClick={(e) => { if (!e.ctrlKey && !e.metaKey) { e.preventDefault(); void navigate(c.to); } }}>
              {c.label}
            </BreadcrumbButton>
          </BreadcrumbItem>
        </Fragment>
      ))}
    </Breadcrumb>
  );
}

export interface PageHeaderProps {
  title: ReactNode;
  /** The tab's title when `title` is not text. */
  documentTitle?: string;
  breadcrumbs?: readonly Crumb[];
  /** A StatusBadge or a save state. */
  state?: ReactNode;
  /** One primary action at most. */
  primary?: ReactNode;
  /** Other buttons shown beside the primary one (Test beside Publish). */
  secondary?: ReactNode;
  /** The rest, in the overflow menu. */
  more?: readonly MenuAction[];
}

export function PageHeader({ title, documentTitle, breadcrumbs = [], state, primary, secondary, more = [] }: PageHeaderProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const tab = documentTitle ?? (typeof title === 'string' ? title : undefined);
  useEffect(() => {
    if (tab !== undefined) document.title = t('page.documentTitle', { title: tab });
  }, [tab, t]);
  return (
    <div className={styles.header}>
      <Breadcrumbs items={breadcrumbs} />
      <div className={styles.titleRow}>
        <Title3 as="h1" className={styles.title}>{title}</Title3>
        {state}
        <span className={styles.grow} />
        <div className={styles.actions}>
          {secondary}
          {primary}
          <ActionMenu actions={more} />
        </div>
      </div>
    </div>
  );
}

export interface PageProps extends PageHeaderProps {
  children: ReactNode;
  /** Content that lays itself out to the edges (a canvas, a split view). */
  flush?: boolean;
}

export function Page({ children, flush = false, ...header }: PageProps) {
  const styles = useStyles();
  return (
    <div className={styles.page}>
      <PageHeader {...header} />
      <div className={mergeClasses(styles.body, flush && styles.flush)}>{children}</div>
    </div>
  );
}
