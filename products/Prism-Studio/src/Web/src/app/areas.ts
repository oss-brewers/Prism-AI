// The areas of the client (design 12, section 3), in the navigation's order: who sees each, which work on a narrow screen (section 4.2), and
// each one's shortcut (section 5.6). An area a person cannot use is absent from their navigation, not shown disabled.
import {
  AppsFilled, AppsRegular, BookFilled, BookRegular, DataPieFilled, DataPieRegular, DatabaseMultipleFilled,
  DatabaseMultipleRegular, HistoryFilled, HistoryRegular, HomeFilled, HomeRegular, MailInboxFilled, MailInboxRegular, PersonFilled, PersonRegular, SettingsFilled,
  SettingsRegular, ShieldKeyholeFilled, ShieldKeyholeRegular, WrenchFilled, WrenchRegular, type FluentIcon,
} from '@fluentui/react-icons';
import type { TextKey } from '@/i18n/i18n';
import { atLeast, type Role } from './session';

export type AreaId = 'home' | 'solutions' | 'apps' | 'inbox' | 'runs' | 'catalogue' | 'context' | 'operate' | 'settings' | 'admin' | 'account';

export interface Area {
  id: AreaId;
  /** Under /w/:workspace, or from the root for Admin and Account. */
  path: string;
  inWorkspace: boolean;
  title: TextKey;
  icon: FluentIcon;
  iconCurrent: FluentIcon;
  minimumRole?: Role;
  capability?: 'context';
  operatorOnly?: boolean;
  /** Works below 768 px. */
  narrow: boolean;
  shortcut?: string;
  foot?: boolean;
  /** In the rail; Account is reached from the account menu. */
  inNav: boolean;
}

export const areas: readonly Area[] = [
  { id: 'home', path: '', inWorkspace: true, title: 'area.home.title', icon: HomeRegular, iconCurrent: HomeFilled, narrow: true, shortcut: 'g h', inNav: true },
  { id: 'solutions', path: 'solutions', inWorkspace: true, title: 'area.solutions.title', icon: WrenchRegular, iconCurrent: WrenchFilled, minimumRole: 'builder', narrow: false, shortcut: 'g b', inNav: true },
  { id: 'apps', path: 'apps', inWorkspace: true, title: 'area.apps.title', icon: AppsRegular, iconCurrent: AppsFilled, narrow: true, shortcut: 'g a', inNav: true },
  { id: 'inbox', path: 'inbox', inWorkspace: true, title: 'area.inbox.title', icon: MailInboxRegular, iconCurrent: MailInboxFilled, narrow: true, shortcut: 'g i', inNav: true },
  { id: 'runs', path: 'runs', inWorkspace: true, title: 'area.runs.title', icon: HistoryRegular, iconCurrent: HistoryFilled, narrow: true, shortcut: 'g r', inNav: true },
  { id: 'catalogue', path: 'catalogue', inWorkspace: true, title: 'area.catalogue.title', icon: BookRegular, iconCurrent: BookFilled, minimumRole: 'builder', narrow: false, shortcut: 'g c', inNav: true },
  { id: 'context', path: 'context', inWorkspace: true, title: 'area.context.title', icon: DatabaseMultipleRegular, iconCurrent: DatabaseMultipleFilled, capability: 'context', narrow: false, inNav: true },
  { id: 'operate', path: 'operate', inWorkspace: true, title: 'area.operate.title', icon: DataPieRegular, iconCurrent: DataPieFilled, minimumRole: 'admin', narrow: false, inNav: true },
  { id: 'settings', path: 'settings', inWorkspace: true, title: 'area.settings.title', icon: SettingsRegular, iconCurrent: SettingsFilled, minimumRole: 'admin', narrow: false, foot: true, inNav: true },
  { id: 'admin', path: '/admin', inWorkspace: false, title: 'area.admin.title', icon: ShieldKeyholeRegular, iconCurrent: ShieldKeyholeFilled, operatorOnly: true, narrow: false, foot: true, inNav: true },
  { id: 'account', path: '/me', inWorkspace: false, title: 'area.account.title', icon: PersonRegular, iconCurrent: PersonFilled, narrow: true, inNav: false },
];

export function areaById(id: AreaId): Area {
  return areas.find((a) => a.id === id)!;
}

export interface Access {
  role: string | undefined;
  capabilities: { context: boolean } | undefined;
  isOperator: boolean;
}

export function canUse(area: Area, access: Access): boolean {
  if (area.operatorOnly) return access.isOperator;
  if (area.capability !== undefined && access.capabilities?.[area.capability] !== true) return false;
  if (area.minimumRole !== undefined && !atLeast(access.role, area.minimumRole)) return false;
  return true;
}

export function hrefOf(area: Area, workspace: string | undefined): string {
  if (!area.inWorkspace) return area.path;
  if (workspace === undefined) return '/';
  return area.path === '' ? `/w/${workspace}` : `/w/${workspace}/${area.path}`;
}

/** The area a path is in. */
export function areaOfPath(pathname: string): AreaId | undefined {
  if (pathname.startsWith('/admin')) return 'admin';
  if (pathname.startsWith('/me')) return 'account';
  const m = /^\/w\/[^/]+(?:\/([^/?#]+))?/.exec(pathname);
  if (!m) return undefined;
  const segment = m[1];
  if (segment === undefined) return 'home';
  return areas.find((a) => a.inWorkspace && a.path === segment)?.id;
}
