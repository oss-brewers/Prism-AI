// The outline (L10, section 6.10; STU-CNV-7): the graph as a list of its nodes, each with its connections, and every edit of the canvas by
// keyboard: add a step, rename, open its settings, connect it to another (targets offered with their verdicts), and delete. It is the canvas
// for a screen reader, driven by the same commands, and every change is announced.
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { announce } from '@/lib/announce';
import { Button, Caption1, Field, makeStyles, Select, Text, tokens } from '@/ui/primitives';
import { defaultPort } from './document';
import { exhaustedTypes, outputPorts } from './catalogue';
import { rememberType } from './Palette';
import { useCanvas, useCanvasStore } from './store';

const useStyles = makeStyles({
  root: { display: 'grid', gap: tokens.spacingVerticalM, padding: tokens.spacingHorizontalM },
  add: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap' },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  node: { display: 'grid', gap: tokens.spacingVerticalXXS, padding: tokens.spacingHorizontalS, border: `1px solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusMedium },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  grow: { flexGrow: 1 },
  connections: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL },
  muted: { color: tokens.colorNeutralForeground3 },
});

function ConnectRow({ source, onDone }: { source: string; onDone: () => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const nodes = useCanvas((s) => s.nodes);
  const catalogue = useCanvas((s) => s.catalogue);
  const { check, connect } = useCanvasStore().getState();
  const node = nodes.find((n) => n.id === source)!;
  const ports = outputPorts(catalogue.get(node.data.node.type), node.data.node.config);
  const [port, setPort] = useState(ports.includes(defaultPort) || ports.length === 0 ? defaultPort : ports[0]!);
  const [target, setTarget] = useState('');
  const options = nodes.filter((n) => n.id !== source).map((n) => ({ node: n, verdict: check({ source, sourcePort: port, target: n.id }) }));
  return (
    <div className={styles.row}>
      {ports.length > 1 && (
        <Field label={t('canvas.outline.port')}>
          <Select value={port} onChange={(_, d) => setPort(d.value)}>{ports.map((p) => <option key={p} value={p}>{p}</option>)}</Select>
        </Field>
      )}
      <Field label={t('canvas.outline.target')}>
        <Select value={target} onChange={(_, d) => setTarget(d.value)}>
          <option value="">{t('canvas.form.choose')}</option>
          {options.map(({ node: n, verdict }) => (
            <option key={n.id} value={n.id} disabled={!verdict.ok}>
              {verdict.ok ? (n.data.node.name ?? n.id) : `${n.data.node.name ?? n.id} — ${t(verdict.reason)}`}
            </option>
          ))}
        </Select>
      </Field>
      <Button appearance="primary" disabled={target === ''} onClick={() => {
        const v = connect({ source, sourcePort: port, target });
        const to = nodes.find((n) => n.id === target)?.data.node.name ?? target;
        announce(v.ok ? t('canvas.announce.connected', { from: node.data.node.name ?? source, to }) : t(v.reason));
        onDone();
      }}>{t('canvas.outline.connect')}</Button>
      <Button onClick={onDone}>{t('common.cancel')}</Button>
    </div>
  );
}

export function Outline({ onAdd, initialConnect = null }: { onAdd: (typeId: string) => string | null; /** Opens on this node's connection (C on the canvas). */ initialConnect?: string | null }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const nodes = useCanvas((s) => s.nodes);
  const edges = useCanvas((s) => s.edges);
  const catalogue = useCanvas((s) => s.catalogue);
  const readOnly = useCanvas((s) => s.readOnly);
  const { openConfig, removeNodes, select, focus } = useCanvasStore().getState();
  const [type, setType] = useState('');
  const [connecting, setConnecting] = useState<string | null>(initialConnect);
  const exhausted = exhaustedTypes(catalogue, nodes.map((n) => n.data.node));
  const usable = [...catalogue.values()].filter((d) => d.enabled && !exhausted.has(d.typeId));
  const nameOf = (id: string) => nodes.find((n) => n.id === id)?.data.node.name ?? id;
  return (
    <section className={styles.root} aria-label={t('canvas.outline.title')}>
      {readOnly === false && (
        <div className={styles.add}>
          <Field label={t('canvas.outline.addType')}>
            <Select value={type} onChange={(_, d) => setType(d.value)}>
              <option value="">{t('canvas.form.choose')}</option>
              {usable.map((d) => <option key={d.typeId} value={d.typeId}>{d.displayName}</option>)}
            </Select>
          </Field>
          <Button disabled={type === ''} onClick={() => {
            const id = onAdd(type);
            if (id) { rememberType(type); announce(t('canvas.announce.added', { name: catalogue.get(type)?.displayName ?? type })); setType(''); }
          }}>{t('canvas.outline.add')}</Button>
        </div>
      )}
      {nodes.length === 0 ? <Text className={styles.muted}>{t('canvas.outline.empty')}</Text> : (
        <ul className={styles.list} aria-label={t('canvas.outline.steps')}>
          {nodes.map((n) => {
            const out = edges.filter((e) => e.source === n.id);
            const name = n.data.node.name ?? n.id;
            return (
              <li key={n.id} className={styles.node} aria-label={name}>
                <div className={styles.row}>
                  <Text weight="semibold" className={styles.grow}>{name} <Caption1 className={styles.muted}>{catalogue.get(n.data.node.type)?.displayName ?? n.data.node.type}</Caption1></Text>
                  <Button size="small" onClick={() => { select([n.id]); focus(n.id); openConfig(n.id); }} aria-label={t('canvas.outline.open', { name })}>{t('canvas.outline.settings')}</Button>
                  {readOnly === false && <Button size="small" onClick={() => setConnecting(n.id)} aria-label={t('canvas.outline.connectFrom', { name })}>{t('canvas.outline.connect')}</Button>}
                  {readOnly === false && (
                    <Button size="small" onClick={() => { removeNodes([n.id]); announce(t('canvas.announce.removed', { name })); }} aria-label={t('canvas.outline.delete', { name })}>
                      {t('canvas.outline.remove')}
                    </Button>
                  )}
                </div>
                {out.length > 0 && (
                  <ul className={styles.connections} aria-label={t('canvas.outline.connectionsOf', { name })}>
                    {out.map((e) => <li key={e.id}><Text size={200}>{t('canvas.outline.edge', { to: nameOf(e.target), port: e.sourceHandle ?? defaultPort })}</Text></li>)}
                  </ul>
                )}
                {connecting === n.id && <ConnectRow source={n.id} onDone={() => setConnecting(null)} />}
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}
