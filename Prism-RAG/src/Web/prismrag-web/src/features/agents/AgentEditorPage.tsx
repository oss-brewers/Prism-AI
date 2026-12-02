import { Spinner, Text } from '@fluentui/react-components';
import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import { agentDraftSource, agentKeys, useAgent } from '@/api/agents';
import { useSessionStore } from '@/api/client';
import { CanvasEditor } from '@/canvas/CanvasEditor';

/** The canvas of an agent (FR-AGT-001, 003, 004): its draft, edited, checked, published and restored. */
export function AgentEditorPage() {
  const { t } = useTranslation('canvas');
  const { agentId = '' } = useParams();
  const workspace = useSessionStore((state) => state.workspace);
  const agent = useAgent(agentId);
  const source = useMemo(() => agentDraftSource(agentId), [agentId]);
  if (agent.isError) {
    return <Text role="alert">{t('editor.notFound')}</Text>;
  }

  if (!agent.data) {
    return <Spinner label={t('editor.loading')} />;
  }

  return <CanvasEditor source={source} title={agent.data.name} queryKey={agentKeys.agent(workspace, agentId)} />;
}
