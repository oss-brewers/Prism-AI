// The application shell (design 12, section 4.1): the top bar (the mark, the workspace switcher, the palette's field, the inbox's count, help
// and the account), the navigation rail (expanded from 1280 px, icons below, a drawer below 768 px, the person's choice kept), the banners,
// and the content, which scrolls on its own. Skip links lead to the content and to the navigation; the landmarks are the banner, the
// navigation and main.
import {
  Button, CounterBadge, makeStyles, Menu, MenuDivider, MenuGroup,
  MenuGroupHeader, MenuItem, MenuItemRadio, MenuList, MenuPopover, MenuTrigger, mergeClasses, Popover, PopoverSurface,
  PopoverTrigger, Text, tokens, Tooltip, type MenuProps,
} from '@fluentui/react-components';
import {
  AlertRegular, ChevronDownRegular, NavigationRegular, PanelLeftContractRegular, PanelLeftExpandRegular,
  QuestionCircleRegular, SearchRegular, type FluentIcon,
} from '@fluentui/react-icons';
import { lazy, Suspense, useState, type ReactElement, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate } from 'react-router';
import { usePreferences } from '@/lib/preferences';
import { breakpoints, useMinWidth } from './media';
import { afterMenuCloses, type MenuAction } from './Menus';
import { formatShortcut } from './shortcuts';
import { StatusBadge, type Status } from './StatusBadge';

const NavDrawer = lazy(() => import('./NavDrawer'));
const WorkspaceList = lazy(() => import('./WorkspaceList'));

/** A person's initials in a circle: the account button's face, without a picture to load. */
function initialsOf(name: string): string {
  const words = name.trim().split(/\s+/).filter(Boolean);
  return ((words[0]?.[0] ?? '') + (words.length > 1 ? (words[words.length - 1]?.[0] ?? '') : '')).toUpperCase();
}

export interface NavItem {
  id: string;
  label: string;
  href: string;
  icon: FluentIcon;
  iconCurrent: FluentIcon;
  /** A count beside the item (the inbox). */
  count?: number;
  /** Settings and Admin sit at the foot. */
  foot?: boolean;
}

export interface WorkspaceOption {
  slug: string;
  name: string;
  /** Shown when the workspace is not active. */
  state?: Status;
}

export interface AccountMenu {
  name: string;
  sections: readonly { label?: string; actions: readonly MenuAction[] }[];
  /** A group of choices with one chosen, such as the theme. */
  choices?: readonly { name: string; label: string; value: string; options: readonly { value: string; label: string }[]; onChange: (value: string) => void }[];
}

export interface AppShellProps {
  nav: readonly NavItem[];
  current: string | undefined;
  workspaces: readonly WorkspaceOption[];
  workspace: WorkspaceOption | undefined;
  onSwitchWorkspace: (slug: string) => void;
  onOpenPalette: () => void;
  paletteShortcut: string;
  inbox?: { count: number; href: string };
  help: readonly MenuAction[];
  account: AccountMenu;
  banners?: ReactNode;
  children: ReactNode;
}

const useStyles = makeStyles({
  root: {
    display: 'grid', gridTemplateRows: 'auto auto 1fr', height: '100dvh', overflow: 'hidden', backgroundColor: tokens.colorNeutralBackground2,
  },
  skip: {
    position: 'absolute', insetInlineStart: tokens.spacingHorizontalS, top: '-100px', zIndex: 1000, padding: tokens.spacingHorizontalS,
    backgroundColor: tokens.colorNeutralBackground1, color: tokens.colorBrandForegroundLink, borderRadius: tokens.borderRadiusMedium,
    boxShadow: tokens.shadow16, ':focus': { top: tokens.spacingVerticalS },
  },
  top: {
    display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalM, height: '48px', paddingInline: tokens.spacingHorizontalM,
    backgroundColor: tokens.colorNeutralBackground1, borderBottom: `1px solid ${tokens.colorNeutralStroke2}`, minWidth: 0,
  },
  mark: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, color: tokens.colorNeutralForeground1, textDecorationLine: 'none', flexShrink: 0 },
  markImage: { width: '24px', height: '24px' },
  paletteField: {
    flexGrow: 1, maxWidth: '480px', marginInline: 'auto', justifyContent: 'space-between', color: tokens.colorNeutralForeground3, fontWeight: tokens.fontWeightRegular,
  },
  paletteText: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, overflow: 'hidden', whiteSpace: 'nowrap' },
  keys: { fontFamily: tokens.fontFamilyMonospace, color: tokens.colorNeutralForeground3 },
  topActions: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalXS, flexShrink: 0 },
  inboxButton: { position: 'relative' },
  inboxCount: { position: 'absolute', top: '2px', insetInlineEnd: '2px' },
  body: { display: 'flex', minHeight: 0, overflow: 'hidden' },
  rail: {
    display: 'flex', flexDirection: 'column', flexShrink: 0, gap: tokens.spacingVerticalXXS, padding: tokens.spacingVerticalS,
    backgroundColor: tokens.colorNeutralBackground1, borderRight: `1px solid ${tokens.colorNeutralStroke2}`, overflowY: 'auto',
    transitionProperty: 'width', transitionDuration: tokens.durationFast,
    '@media (prefers-reduced-motion: reduce)': { transitionDuration: '0s' },
  },
  railExpanded: { width: '240px', boxSizing: 'border-box' },
  railCollapsed: { width: '56px', boxSizing: 'border-box', alignItems: 'center' },
  navList: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXXS },
  foot: { marginBlockStart: 'auto' },
  footRule: { borderTop: `1px solid ${tokens.colorNeutralStroke2}`, paddingTop: tokens.spacingVerticalXS },
  initials: {
    display: 'inline-grid', placeItems: 'center', width: '28px', height: '28px', borderRadius: tokens.borderRadiusCircular,
    backgroundColor: tokens.colorBrandBackground, color: tokens.colorNeutralForegroundOnBrand, fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
  },
  navLink: {
    display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalM, minHeight: '40px', paddingInline: tokens.spacingHorizontalS,
    borderRadius: tokens.borderRadiusMedium, color: tokens.colorNeutralForeground2, textDecorationLine: 'none', position: 'relative',
    ':hover': { backgroundColor: tokens.colorNeutralBackground1Hover, color: tokens.colorNeutralForeground1 },
    ':focus-visible': { outline: `2px solid ${tokens.colorStrokeFocus2}`, outlineOffset: '-2px' },
  },
  navLinkCollapsed: { width: '40px', justifyContent: 'center', paddingInline: 0 },
  navCurrent: {
    backgroundColor: tokens.colorNeutralBackground1Selected, color: tokens.colorBrandForeground1, fontWeight: tokens.fontWeightSemibold,
    '::before': {
      content: '""', position: 'absolute', insetInlineStart: 0, insetBlock: '8px', width: '3px', borderRadius: tokens.borderRadiusCircular,
      backgroundColor: tokens.colorCompoundBrandStroke,
    },
  },
  navIcon: { fontSize: '20px', flexShrink: 0 },
  navCount: { marginInlineStart: 'auto' },
  navCountCollapsed: { position: 'absolute', top: '2px', insetInlineEnd: '0' },
  toggle: { marginBlockStart: tokens.spacingVerticalS },
  main: { flexGrow: 1, minWidth: 0, minHeight: 0, overflow: 'auto', backgroundColor: tokens.colorNeutralBackground1, outlineStyle: 'none' },
  switcher: { maxWidth: '240px', minWidth: 0 },
  switcherText: { overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' },
  switcherSurface: { width: '320px', display: 'grid', gap: tokens.spacingVerticalS },
});

function SkipLinks() {
  const { t } = useTranslation();
  const styles = useStyles();
  return (
    <>
      <a className={styles.skip} href="#main-content">{t('shell.skipToContent')}</a>
      <a className={styles.skip} href="#main-nav">{t('shell.skipToNav')}</a>
    </>
  );
}

export function WorkspaceSwitcher({ workspaces, current, onSwitch }: { workspaces: readonly WorkspaceOption[]; current: WorkspaceOption | undefined; onSwitch: (slug: string) => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [open, setOpen] = useState(false);
  return (
    <Popover open={open} onOpenChange={(_, d) => setOpen(d.open)} positioning="below-start" trapFocus>
      <PopoverTrigger disableButtonEnhancement>
        <Button className={styles.switcher} appearance="subtle" icon={<ChevronDownRegular />} iconPosition="after"
          aria-label={t('shell.workspace.switch', { name: current?.name ?? '' })}>
          <span className={styles.switcherText}>{current?.name ?? t('shell.workspace.choose')}</span>
          {current?.state !== undefined && <StatusBadge status={current.state} />}
        </Button>
      </PopoverTrigger>
      <PopoverSurface className={styles.switcherSurface} aria-label={t('shell.workspace.title')}>
        <Suspense fallback={null}>
          {open && <WorkspaceList workspaces={workspaces} current={current} onChoose={(slug) => { setOpen(false); onSwitch(slug); }} />}
        </Suspense>
      </PopoverSurface>
    </Popover>
  );
}

function NavLinks({ items, current, expanded, onNavigate }: { items: readonly NavItem[]; current: string | undefined; expanded: boolean; onNavigate?: () => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  return (
    <ul className={styles.navList}>
      {items.map((item) => {
        const isCurrent = item.id === current;
        const Icon = isCurrent ? item.iconCurrent : item.icon;
        const countLabel = item.count !== undefined && item.count > 0 ? t('shell.navCount', { label: item.label, count: item.count }) : item.label;
        const link = (
          <Link to={item.href} className={mergeClasses(styles.navLink, !expanded && styles.navLinkCollapsed, isCurrent && styles.navCurrent)}
            aria-current={isCurrent ? 'page' : undefined} aria-label={expanded ? undefined : countLabel} onClick={onNavigate} data-area={item.id}>
            <Icon className={styles.navIcon} aria-hidden />
            {expanded && <span>{item.label}</span>}
            {item.count !== undefined && item.count > 0 && (
              <CounterBadge className={expanded ? styles.navCount : styles.navCountCollapsed} count={item.count} size="small" aria-hidden
                color={expanded ? 'brand' : 'danger'} />
            )}
          </Link>
        );
        return <li key={item.id}>{expanded ? link : <Tooltip content={countLabel} relationship="description" positioning="after">{link}</Tooltip>}</li>;
      })}
    </ul>
  );
}

export function NavRail({ items, current, expanded, onToggle, onNavigate, drawer = false }: {
  items: readonly NavItem[]; current: string | undefined; expanded: boolean; onToggle?: () => void; onNavigate?: () => void; drawer?: boolean;
}) {
  const { t } = useTranslation();
  const styles = useStyles();
  const main = items.filter((i) => !i.foot);
  const foot = items.filter((i) => i.foot);
  return (
    <nav id="main-nav" aria-label={t('shell.navigation')} tabIndex={-1}
      className={drawer ? undefined : mergeClasses(styles.rail, expanded ? styles.railExpanded : styles.railCollapsed)}>
      <NavLinks items={main} current={current} expanded={expanded} {...(onNavigate ? { onNavigate } : {})} />
      <div className={mergeClasses(styles.foot, foot.length > 0 && styles.footRule)}>
        <NavLinks items={foot} current={current} expanded={expanded} {...(onNavigate ? { onNavigate } : {})} />
        {onToggle && (
          <Tooltip content={expanded ? t('shell.collapseNav') : t('shell.expandNav')} relationship="label" positioning="after">
            <Button className={styles.toggle} appearance="subtle" icon={expanded ? <PanelLeftContractRegular /> : <PanelLeftExpandRegular />}
              aria-expanded={expanded} onClick={onToggle} />
          </Tooltip>
        )}
      </div>
    </nav>
  );
}

function AccountButton({ account }: { account: AccountMenu }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const checked: MenuProps['checkedValues'] = Object.fromEntries((account.choices ?? []).map((c) => [c.name, [c.value]]));
  return (
    <Menu checkedValues={checked} onCheckedValueChange={(_, d) => account.choices?.find((c) => c.name === d.name)?.onChange(d.checkedItems[0] ?? '')}>
      <MenuTrigger disableButtonEnhancement>
        <Tooltip content={t('shell.account', { name: account.name })} relationship="label">
          <Button appearance="subtle" shape="circular" icon={<span className={styles.initials} aria-hidden>{initialsOf(account.name)}</span>} />
        </Tooltip>
      </MenuTrigger>
      <MenuPopover>
        <MenuList>
          {account.sections.map((section, i) => (
            <MenuGroup key={section.label ?? i}>
              {i > 0 && <MenuDivider />}
              {section.label !== undefined && <MenuGroupHeader>{section.label}</MenuGroupHeader>}
              {section.actions.map((a) => <MenuItem key={a.id} icon={(a.icon as ReactElement | undefined) ?? null} onClick={afterMenuCloses(a.onSelect)} disabled={a.disabled ?? false}>{a.label}</MenuItem>)}
            </MenuGroup>
          ))}
          {(account.choices ?? []).map((c) => (
            <MenuGroup key={c.name}>
              <MenuDivider />
              <MenuGroupHeader>{c.label}</MenuGroupHeader>
              {c.options.map((o) => <MenuItemRadio key={o.value} name={c.name} value={o.value}>{o.label}</MenuItemRadio>)}
            </MenuGroup>
          ))}
        </MenuList>
      </MenuPopover>
    </Menu>
  );
}

export function TopBar({ workspaces, workspace, onSwitchWorkspace, onOpenPalette, paletteShortcut, inbox, help, account, onOpenNav }: Omit<AppShellProps, 'nav' | 'current' | 'children' | 'banners'> & { onOpenNav?: () => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const wide = useMinWidth(breakpoints.narrow);
  return (
    <header className={styles.top}>
      {onOpenNav && (
        <Tooltip content={t('shell.openNav')} relationship="label">
          <Button appearance="subtle" icon={<NavigationRegular />} onClick={onOpenNav} />
        </Tooltip>
      )}
      <Link to={workspace ? `/w/${workspace.slug}` : '/'} className={styles.mark} aria-label={t('shell.home')}>
        <img src="/prism.svg" alt="" className={styles.markImage} />
        {wide && <Text weight="semibold">{t('app.name')}</Text>}
      </Link>
      <WorkspaceSwitcher workspaces={workspaces} current={workspace} onSwitch={onSwitchWorkspace} />
      <Button className={styles.paletteField} onClick={onOpenPalette} aria-keyshortcuts={paletteShortcut.replace('$mod', 'Control')} aria-label={t('shell.palette')}>
        <span className={styles.paletteText}><SearchRegular aria-hidden />{wide && t('shell.palette')}</span>
        {wide && <span className={styles.keys} aria-hidden>{formatShortcut(paletteShortcut)}</span>}
      </Button>
      <div className={styles.topActions}>
        {inbox && (
          <Tooltip content={t('shell.inbox', { count: inbox.count })} relationship="label">
            <Button className={styles.inboxButton} appearance="subtle" icon={<AlertRegular />} as="a" href={inbox.href}
              onClick={(e) => { if (!e.ctrlKey && !e.metaKey) { e.preventDefault(); void navigate(inbox.href); } }}>
              {inbox.count > 0 && <CounterBadge className={styles.inboxCount} count={inbox.count} size="small" aria-hidden />}
            </Button>
          </Tooltip>
        )}
        <Menu>
          <MenuTrigger disableButtonEnhancement>
            <Tooltip content={t('shell.help')} relationship="label">
              <Button appearance="subtle" icon={<QuestionCircleRegular />} />
            </Tooltip>
          </MenuTrigger>
          <MenuPopover>
            <MenuList>
              {help.map((a) => <MenuItem key={a.id} onClick={afterMenuCloses(a.onSelect)} secondaryContent={a.shortcut === undefined ? null : formatShortcut(a.shortcut)}>{a.label}</MenuItem>)}
            </MenuList>
          </MenuPopover>
        </Menu>
        <AccountButton account={account} />
      </div>
    </header>
  );
}

export function AppShell({ nav, current, banners, children, ...top }: AppShellProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const narrow = !useMinWidth(breakpoints.narrow);
  const roomy = useMinWidth(breakpoints.navExpanded);
  const chosen = usePreferences((s) => s.navExpanded);
  const setExpanded = usePreferences((s) => s.setNavExpanded);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const expanded = chosen ?? roomy;

  return (
    <div className={styles.root}>
      <SkipLinks />
      <TopBar {...top} {...(narrow ? { onOpenNav: () => setDrawerOpen(true) } : {})} />
      <div>{banners}</div>
      <div className={styles.body}>
        {narrow ? (
          <Suspense fallback={null}>
            {drawerOpen && (
              <NavDrawer open onOpenChange={setDrawerOpen} title={t('app.name')} label={t('shell.navigation')}>
                <NavRail items={nav} current={current} expanded drawer onNavigate={() => setDrawerOpen(false)} />
              </NavDrawer>
            )}
          </Suspense>
        ) : (
          <NavRail items={nav} current={current} expanded={expanded} onToggle={() => setExpanded(!expanded)} />
        )}
        <main id="main-content" className={styles.main} tabIndex={-1}>
          {children}
        </main>
      </div>
    </div>
  );
}
