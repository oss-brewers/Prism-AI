// Settings (design 12, section 6.12): the workspace, members and groups, keys and embed tokens, policy, retention, a person's data (privacy),
// outbound webhooks.
import { useTranslation } from 'react-i18next';
import { Navigate, Route, Routes, useLocation, useNavigate } from 'react-router';
import type { TextKey } from '@/i18n/i18n';
import { Page } from '@/ui/Page';
import { makeStyles, Tab, TabList, tokens } from '@/ui/primitives';
import { useQuery } from '@tanstack/react-query';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { useRequiredWorkspace } from '@/lib/session';
import BindingsPage from './BindingsPage';
import KeysPage from './KeysPage';
import MembersPage from './MembersPage';
import OutboundWebhooksPage from './OutboundWebhooksPage';
import PolicyPage from './PolicyPage';
import PrivacyPage from './PrivacyPage';
import RetentionPage from './RetentionPage';
import WorkspacePage from './WorkspacePage';

const sections: readonly { id: string; title: TextKey }[] = [
  { id: 'workspace', title: 'settings.workspace' },
  { id: 'members', title: 'settings.members' },
  { id: 'keys', title: 'settings.keys' },
  { id: 'policy', title: 'settings.policy' },
  { id: 'retention', title: 'settings.retention' },
  { id: 'privacy', title: 'settings.privacy' },
  { id: 'webhooks', title: 'apps.outbound.title' },
  { id: 'bindings', title: 'settings.bindings' },
];

const useStyles = makeStyles({
  tabs: { marginBlockEnd: tokens.spacingVerticalL },
});

export default function SettingsArea() {
  const { t } = useTranslation();
  const styles = useStyles();
  const location = useLocation();
  const navigate = useNavigate();
  const ws = useRequiredWorkspace().slug;
  // Context bindings are a section only with the capability: without it Studio shows no trace of the context component.
  const capabilities = useQuery({ queryKey: key(ws, 'catalog', 'capabilities'), queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/catalog/capabilities', { signal, params: { path: { workspace: ws } } })).data! });
  const shown = sections.filter((s) => s.id !== 'bindings' || capabilities.data?.context === true);
  const current = shown.find((s) => location.pathname.split('/').includes(s.id))?.id ?? 'members';
  // The area's own address, whatever section is open: a tab goes to its section from there.
  const base = location.pathname.slice(0, location.pathname.indexOf('/settings') + '/settings'.length);
  return (
    <Page title={t('area.settings.title')}>
      <TabList className={styles.tabs} selectedValue={current} onTabSelect={(_, d) => void navigate(`${base}/${String(d.value)}`)} aria-label={t('settings.sections')}>
        {shown.map((s) => <Tab key={s.id} value={s.id}>{t(s.title)}</Tab>)}
      </TabList>
      <Routes>
        <Route index element={<Navigate to="members" replace />} />
        <Route path="workspace" element={<WorkspacePage />} />
        <Route path="members" element={<MembersPage />} />
        <Route path="keys" element={<KeysPage />} />
        <Route path="policy" element={<PolicyPage />} />
        <Route path="retention" element={<RetentionPage />} />
        <Route path="privacy" element={<PrivacyPage workspace={ws} />} />
        <Route path="webhooks" element={<OutboundWebhooksPage />} />
        {capabilities.data?.context === true && <Route path="bindings" element={<BindingsPage />} />}
      </Routes>
    </Page>
  );
}
