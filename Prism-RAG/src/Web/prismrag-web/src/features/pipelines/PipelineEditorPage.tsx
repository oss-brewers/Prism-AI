import { Spinner, Text } from '@fluentui/react-components';
import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import { useSessionStore } from '@/api/client';
import { pipelineDraftSource, pipelineKeys, usePipeline } from '@/api/pipelines';
import { CanvasEditor } from '@/canvas/CanvasEditor';

import { PipelineTestRunPanel } from './PipelineTestRunPanel';

/** The canvas of a custom ingestion pipeline (FR-ING-030…032): the pipeline palette with its cardinality rules. */
export function PipelineEditorPage() {
  const { t } = useTranslation('canvas');
  const { t: tAgents } = useTranslation('agents');
  const { pipelineId = '' } = useParams();
  const workspace = useSessionStore((state) => state.workspace);
  const pipeline = usePipeline(pipelineId);
  const source = useMemo(() => pipelineDraftSource(pipelineId), [pipelineId]);
  if (pipeline.isError) {
    return <Text role="alert">{t('editor.notFound')}</Text>;
  }

  if (!pipeline.data) {
    return <Spinner label={t('editor.loading')} />;
  }

  return (
    <CanvasEditor
      source={source}
      title={pipeline.data.name}
      queryKey={pipelineKeys.one(workspace, pipelineId)}
      extensions={{
        panels: [
          {
            value: 'test',
            label: tAgents('pipelineTest.tab'),
            render: () => <PipelineTestRunPanel pipelineId={pipelineId} />,
          },
        ],
      }}
    />
  );
}
