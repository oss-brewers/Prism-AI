// Settings (design 12, section 6.12): the workspace, members and groups, keys and embed tokens, policy, retention. T13.3 builds members and
// groups; T13.10 builds the rest, which until then introduce themselves.
import { KeyRegular, BuildingRegular, ClockRegular, ShieldTaskRegular } from '@fluentui/react-icons';
import { useTranslation } from 'react-i18next';
import { Navigate, Route, Routes, useLocation, useNavigate } from 'react-router';
import type { TextKey } from '@/i18n/i18n';
import { Page } from '@/ui/Page';
import { makeStyles, Tab, TabList, tokens } from '@/ui/primitives';
import { EmptyState } from '@/ui/States';
import MembersPage from './MembersPage';

const sections: readonly { id: string; title: TextKey }[] = [
  { id: 'workspace', title: 'settings.workspace' },
  { id: 'members', title: 'settings.members' },
  { id: 'keys', title: 'settings.keys' },
  { id: 'policy', title: 'settings.policy' },
  { id: 'retention', title: 'settings.retention' },
];

const later = { workspace: BuildingRegular, keys: KeyRegular, policy: ShieldTaskRegular, retention: ClockRegular } as const;

const useStyles = makeStyles({
  tabs: { marginBlockEnd: tokens.spacingVerticalL },
});

function Later({ id }: { id: keyof typeof later }) {
  const { t } = useTranslation();
  const texts: Record<keyof typeof later, TextKey> = {
    workspace: 'settings.workspaceIntro', keys: 'settings.keysIntro', policy: 'settings.policyIntro', retention: 'settings.retentionIntro',
  };
  return <EmptyState icon={later[id]} title={t(sections.find((s) => s.id === id)!.title)} body={t(texts[id])} />;
}

export default function SettingsArea() {
  const { t } = useTranslation();
  const styles = useStyles();
  const location = useLocation();
  const navigate = useNavigate();
  const current = sections.find((s) => location.pathname.split('/').includes(s.id))?.id ?? 'members';
  // The area's own address, whatever section is open: a tab goes to its section from there.
  const base = location.pathname.slice(0, location.pathname.indexOf('/settings') + '/settings'.length);
  return (
    <Page title={t('area.settings.title')}>
      <TabList className={styles.tabs} selectedValue={current} onTabSelect={(_, d) => void navigate(`${base}/${String(d.value)}`)} aria-label={t('settings.sections')}>
        {sections.map((s) => <Tab key={s.id} value={s.id}>{t(s.title)}</Tab>)}
      </TabList>
      <Routes>
        <Route index element={<Navigate to="members" replace />} />
        <Route path="members" element={<MembersPage />} />
        {(Object.keys(later) as (keyof typeof later)[]).map((id) => <Route key={id} path={id} element={<Later id={id} />} />)}
      </Routes>
    </Page>
  );
}
