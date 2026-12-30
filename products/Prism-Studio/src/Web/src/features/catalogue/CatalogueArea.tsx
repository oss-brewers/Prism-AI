// The catalogue (design 12, section 6.9): what builders may use, set up by an administrator: models and the playground, tools, MCP servers,
// skills, guardrails, sandboxes, prompts and secrets. Builders read it and see each item's risk and whether the policy allows it.
import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, Route, Routes, useLocation, useNavigate } from 'react-router';
import { useRequiredWorkspace } from '@/lib/session';
import { Page } from '@/ui/Page';
import { makeStyles, Tab, TabList, tokens } from '@/ui/primitives';
import { Guardrails, Secrets } from './Governance';
import { Prompts, Skills } from './Library';
import { ModelSettingsPage, Playground } from './Models';
import { McpServerPage } from './McpServerPage';
import { Sandboxes } from './SandboxProfiles';
import { SkillPage } from './SkillPage';
import { ToolPage } from './ToolPage';
import { McpServers, ToolsList } from './Tools';

const useStyles = makeStyles({ tabs: { marginBlockEnd: tokens.spacingVerticalL } });

export const catalogueTabs = ['models', 'playground', 'tools', 'mcp', 'skills', 'guardrails', 'sandboxes', 'prompts', 'secrets'] as const;
type CatalogueTab = (typeof catalogueTabs)[number];

export default function CatalogueArea() {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const location = useLocation();
  const ws = useRequiredWorkspace().slug;
  const base = `/w/${ws}/catalogue`;
  const current: CatalogueTab = useMemo(() => catalogueTabs.find((tab) => location.pathname.startsWith(`${base}/${tab}`)) ?? 'models', [location.pathname, base]);
  return (
    <Page title={t('area.catalogue.title')}>
      <TabList className={styles.tabs} selectedValue={current} onTabSelect={(_, d) => navigate(`${base}/${String(d.value)}`)}>
        {catalogueTabs.map((tab) => <Tab key={tab} value={tab}>{t(`catalogue.tab.${tab}`)}</Tab>)}
      </TabList>
      <Routes>
        <Route index element={<Navigate to="models" replace />} />
        <Route path="models" element={<ModelSettingsPage />} />
        <Route path="playground" element={<Playground />} />
        <Route path="tools" element={<ToolsList />} />
        <Route path="tools/:tool" element={<ToolPage />} />
        <Route path="mcp" element={<McpServers />} />
        <Route path="mcp/:server" element={<McpServerPage />} />
        <Route path="skills" element={<Skills />} />
        <Route path="skills/:skill" element={<SkillPage />} />
        <Route path="guardrails" element={<Guardrails />} />
        <Route path="sandboxes" element={<Sandboxes />} />
        <Route path="prompts" element={<Prompts />} />
        <Route path="secrets" element={<Secrets />} />
      </Routes>
    </Page>
  );
}
