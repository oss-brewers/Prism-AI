// The panel of the selected node (design 12, section 6.4): its name, its findings at the top, and its settings from its schema. An edit is one
// undoable change per field (coalesced while typing), and validation of the node runs at once. A hub's instructions open in a wide editor;
// after a test the node's input, output, time and cost show beneath its settings, and a flow's node may be run alone.
import { DeleteRegular, DismissRegular, FlowchartRegular } from '@fluentui/react-icons';
import { useEffect, useMemo, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { announce } from '@/lib/announce';
import { Button, Caption1, Field, Input, makeStyles, MessageBar, MessageBarBody, Subtitle2, Text, tokens, Tooltip } from '@/ui/primitives';
import { BodyEditor } from './BodyEditor';
import { visualType } from './catalogue';
import { messageOf } from './Checklist';
import { InstructionsEditor, wideFields } from './InstructionsEditor';
import { NodeRun } from './NodeRun';
import { SchemaForm, type DesignOption, type FieldSchema } from './SchemaForm';
import { useCanvas, useCanvasStore } from './store';

const useStyles = makeStyles({
  root: { display: 'grid', alignContent: 'start', gap: tokens.spacingVerticalM, padding: tokens.spacingHorizontalM, overflowY: 'auto', height: '100%', boxSizing: 'border-box' },
  head: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS },
  grow: { flexGrow: 1, minWidth: 0 },
  findings: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL },
});

export function ConfigPanel({ designs, categories }: { designs: readonly DesignOption[]; /** For a container's body editor; without them the body is not offered. */ categories?: readonly { id: string; name: string }[] }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const id = useCanvas((s) => s.configOpen);
  const [editingBody, setEditingBody] = useState(false);
  // A double-click on a step selects its name for typing (design 12, section 6.4).
  const renameRequest = useCanvas((s) => s.renameRequest);
  const nameField = useRef<HTMLInputElement>(null);
  useEffect(() => { if (renameRequest > 0) { nameField.current?.focus(); nameField.current?.select(); } }, [renameRequest]);
  const node = useCanvas((s) => s.nodes.find((n) => n.id === s.configOpen)?.data.node);
  const descriptor = useCanvas((s) => (node ? s.catalogue.get(node.type) : undefined));
  const allFindings = useCanvas((s) => s.findings);
  const findings = useMemo(() => allFindings.filter((f) => f.nodeId === id), [allFindings, id]);
  const readOnly = useCanvas((s) => s.readOnly);
  const { updateConfig, rename, removeNodes, openConfig } = useCanvasStore().getState();
  if (!id || !node) return null;
  const wide = visualType(descriptor) === 'hub' ? wideFields(descriptor?.configSchema as FieldSchema | undefined) : {};
  const wideLabel = wide.text ? String((descriptor?.configSchema as { properties?: Record<string, { title?: string }> }).properties?.[wide.text]?.title ?? wide.text) : '';
  const errors: Record<string, string> = {};
  for (const f of findings) {
    const field = f.pointer?.split('/config/')[1]?.split('/')[0];
    if (field) errors[field] = messageOf(t as never, f);
  }
  return (
    <aside className={styles.root} aria-label={t('canvas.panel.title', { name: node.name ?? node.id })}>
      <div className={styles.head}>
        <div className={styles.grow}>
          <Subtitle2 as="h2">{node.name ?? node.id}</Subtitle2>
          <Caption1 block>{descriptor?.displayName ?? node.type}</Caption1>
        </div>
        <Tooltip content={t('canvas.panel.close')} relationship="label">
          <Button appearance="subtle" icon={<DismissRegular />} onClick={() => openConfig(null)} />
        </Tooltip>
      </div>
      {findings.length > 0 && (
        <MessageBar intent={findings.some((f) => f.severity === 'error') ? 'error' : 'warning'} layout="multiline">
          <MessageBarBody>
            <ul className={styles.findings}>
              {findings.map((f, i) => <li key={`${f.code}-${i}`}>{messageOf(t as never, f)}</li>)}
            </ul>
          </MessageBarBody>
        </MessageBar>
      )}
      <fieldset disabled={readOnly !== false} style={{ border: 0, padding: 0, margin: 0, display: 'grid', gap: tokens.spacingVerticalM }}>
        <Field label={t('canvas.panel.name')}>
          <Input input={{ ref: nameField }} value={node.name ?? ''} onChange={(_, d) => rename(id, d.value)} />
        </Field>
        {descriptor ? (
          <SchemaForm nodeId={id} schema={descriptor.configSchema as FieldSchema} value={node.config ?? {}} designs={designs} errors={errors}
            onChange={(config, field) => updateConfig(id, config, field)} />
        ) : <Text>{t('canvas.panel.unknown', { type: node.type })}</Text>}
      </fieldset>
      {categories && visualType(descriptor) === 'container' && (
        <Button icon={<FlowchartRegular />} onClick={() => setEditingBody(true)}>{t('canvas.body.edit', { count: (node.body?.nodes ?? []).length })}</Button>
      )}
      {editingBody && categories && <BodyEditor id={id} categories={categories} designs={designs} onClose={() => setEditingBody(false)} />}
      {wide.text && <InstructionsEditor id={id} field={wide.text} modelField={wide.model} label={wideLabel} />}
      <NodeRun id={id} />
      {readOnly === false && (
        <Button icon={<DeleteRegular />} onClick={() => { removeNodes([id]); announce(t('canvas.announce.removed', { name: node.name ?? node.id })); }}>
          {t('canvas.panel.delete')}
        </Button>
      )}
    </aside>
  );
}
