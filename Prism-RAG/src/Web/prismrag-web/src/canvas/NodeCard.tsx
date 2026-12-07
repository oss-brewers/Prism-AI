import { makeStyles, mergeClasses, tokens } from '@fluentui/react-components';
import { Handle, Position, type NodeProps } from '@xyflow/react';
import { memo, useMemo } from 'react';
import { useTranslation } from 'react-i18next';

import { hasInput, inputPort, outputPorts } from './catalogue';
import { dragHandleClass } from './canvasSerializer';
import { useCanvas, type CanvasState } from './canvasStore';
import { defaultPort, type NodeType, type StepData, type StepNode } from './document';

/**
 * Counts the renders of each node card while it is enabled: the probe by which a test shows that dragging one node
 * renders that node alone (NFR-PERF-020).
 */
export const renderProbe = {
  enabled: false,
  counts: new Map<string, number>(),
  count(id: string): void {
    if (this.enabled) {
      this.counts.set(id, (this.counts.get(id) ?? 0) + 1);
    }
  },
  reset(): void {
    this.counts.clear();
  },
};

const useStyles = makeStyles({
  card: {
    width: '240px',
    boxSizing: 'border-box',
    borderRadius: tokens.borderRadiusMedium,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke1}`,
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
    boxShadow: tokens.shadow4,
    fontSize: tokens.fontSizeBase200,
  },
  selected: { outlineWidth: tokens.strokeWidthThick, outlineStyle: 'solid', outlineColor: tokens.colorBrandStroke1 },
  focused: { boxShadow: `0 0 0 3px ${tokens.colorStrokeFocus2}` },
  connecting: {
    outlineWidth: tokens.strokeWidthThick,
    outlineStyle: 'dashed',
    outlineColor: tokens.colorPaletteGreenBorder2,
  },
  error: { borderLeftColor: tokens.colorPaletteRedBorder2, borderLeftWidth: '4px' },
  warning: { borderLeftColor: tokens.colorPaletteYellowBorder2, borderLeftWidth: '4px' },
  header: {
    display: 'flex',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalS,
    padding: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalS}`,
    borderBottom: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    fontWeight: tokens.fontWeightSemibold,
  },
  type: { color: tokens.colorNeutralForeground3, fontWeight: tokens.fontWeightRegular },
  lines: { margin: 0, padding: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalS}`, listStyle: 'none' },
  line: { overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' },
  ports: { display: 'flex', flexDirection: 'column', alignItems: 'flex-end', paddingBottom: tokens.spacingVerticalXS },
  port: { position: 'relative', paddingRight: tokens.spacingHorizontalM, color: tokens.colorNeutralForeground2 },
  handle: { width: '10px', height: '10px', backgroundColor: tokens.colorBrandBackground },
  container: {
    width: '100%',
    height: '100%',
    boxSizing: 'border-box',
    borderRadius: tokens.borderRadiusLarge,
    border: `${tokens.strokeWidthThick} dashed ${tokens.colorNeutralStroke1}`,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  containerHeader: {
    height: '40px',
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
    padding: `0 ${tokens.spacingHorizontalM}`,
    cursor: 'grab',
    fontWeight: tokens.fontWeightSemibold,
    borderBottom: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
  },
  unknown: { color: tokens.colorPaletteRedForeground1 },
  badge: {
    display: 'flex',
    gap: tokens.spacingHorizontalXS,
    padding: `0 ${tokens.spacingHorizontalS} ${tokens.spacingVerticalXXS}`,
    color: tokens.colorNeutralForeground2,
  },
  running: { color: tokens.colorBrandForeground1 },
  done: { color: tokens.colorPaletteGreenForeground1 },
  failed: { color: tokens.colorPaletteRedForeground1 },
  waiting: { color: tokens.colorPaletteMarigoldForeground1 },
});

/**
 * Where the node stands in the run being watched (the run overlay, FR-AGT-040): running, done, failed or waiting,
 * with how long it took and the model tokens it used.
 */
function RunBadge({ id }: { readonly id: string }) {
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const run = useCanvas((state) => state.runStates[id]);
  if (!run) {
    return null;
  }

  const tokens = (run.inputTokens ?? 0) + (run.outputTokens ?? 0);
  return (
    <div className={styles.badge} data-run-status={run.status} role="status">
      <span className={styles[run.status]}>{t(`run.${run.status}`)}</span>
      {run.durationMs === undefined ? null : (
        <span>{t('run.duration', { ms: String(Math.round(run.durationMs)) })}</span>
      )}
      {tokens > 0 ? <span>{t('run.tokens', { count: tokens })}</span> : null}
    </div>
  );
}

function severityOf(state: CanvasState, id: string): 'error' | 'warning' | undefined {
  let found: 'warning' | undefined;
  for (const issue of state.issues) {
    if (issue.nodeId === id) {
      if (issue.severity === 'error') {
        return 'error';
      }

      found = 'warning';
    }
  }

  return found;
}

function text(value: unknown): string | undefined {
  if (typeof value === 'string') {
    return value.length > 0 ? value : undefined;
  }

  return typeof value === 'number' || typeof value === 'boolean' ? String(value) : undefined;
}

function namesOf(value: unknown): string[] {
  return Array.isArray(value)
    ? value.flatMap((item: unknown) => {
        const name = typeof item === 'object' && item !== null ? (item as Record<string, unknown>).name : item;
        return typeof name === 'string' ? [name] : [];
      })
    : [];
}

/**
 * The key settings a card shows: a model and its tools for an Agent node, the datasets a Retrieval node searches, and
 * the first settings of any other type. A Switch's cases and a Categorize node's categories are its ports.
 */
/** A line of a card: a value of the node's configuration, shown as it is, or a sentence of the resource files. */
interface SummaryLine {
  readonly text: string;
  /** True for a configuration value, which is the user's data and is not translated (`translate="no"`). */
  readonly data: boolean;
}

function summaryOf(
  type: NodeType | undefined,
  data: StepData,
  t: (key: 'card.tools' | 'card.datasets', options: { count: number }) => string,
): SummaryLine[] {
  const config = data.config;
  const value = (line: string | undefined): SummaryLine[] => (line === undefined ? [] : [{ text: line, data: true }]);
  const sentence = (line: string): SummaryLine[] => [{ text: line, data: false }];
  switch (data.nodeType) {
    case 'agent':
      return [
        ...value(text(config.model)),
        ...(namesOf(config.tools).length > 0 ? sentence(t('card.tools', { count: namesOf(config.tools).length })) : []),
        ...value(text(config.userPrompt)),
      ];
    case 'retrieval':
      return [
        ...value(text(config.query)),
        ...sentence(t('card.datasets', { count: namesOf(config.datasets).length })),
      ];
    case 'switch':
    case 'categorize':
      return [];
    default: {
      // A setting by its name in the configuration and its value: both are the node's own, as the canvas file holds them.
      const properties = Object.keys((type?.configSchema as { properties?: object } | undefined)?.properties ?? {});
      return properties
        .flatMap((name) => {
          const shown = text(config[name]);
          return shown === undefined ? [] : [{ text: `${name}: ${shown}`, data: true }];
        })
        .slice(0, 2);
    }
  }
}

/** The output handles of a node: one, or one per port with its name beside it. */
function Outputs({ ports }: { ports: readonly { name: string }[] }) {
  const styles = useStyles();
  if (ports.length === 1 && ports[0]?.name === defaultPort) {
    return <Handle type="source" position={Position.Right} id={defaultPort} className={styles.handle} />;
  }

  return (
    <div className={styles.ports}>
      {ports.map((port) => (
        <div key={port.name} className={styles.port} data-port={port.name}>
          <span>{port.name}</span>
          <Handle type="source" position={Position.Right} id={port.name} className={styles.handle} />
        </div>
      ))}
    </div>
  );
}

function useCardState(id: string) {
  const connecting = useCanvas((state) => state.connectingFrom === id);
  const focused = useCanvas((state) => state.focusedId === id);
  const severity = useCanvas((state) => severityOf(state, id));
  return { connecting, focused, severity };
}

/**
 * The card of a node (design 08, section 4.3): drawn from its type's descriptor, with its title, its key settings and
 * typed handles: its input on the left, one handle per output port on the right. A type the catalogue does not know is
 * drawn with its id and kept, not dropped.
 */
export const StepCard = memo(function StepCard({ id, data, selected }: NodeProps<StepNode>) {
  renderProbe.count(id);
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const type = useCanvas((state) => state.catalogue.get(data.nodeType));
  const { connecting, focused, severity } = useCardState(id);
  const ports = useMemo(() => outputPorts(type, data.config), [type, data.config]);
  const lines = useMemo(() => summaryOf(type, data, t), [type, data, t]);
  const title = data.name ?? type?.displayName ?? data.nodeType;

  return (
    <div
      className={mergeClasses(
        styles.card,
        selected && styles.selected,
        focused && styles.focused,
        connecting && styles.connecting,
        severity === 'error' && styles.error,
        severity === 'warning' && styles.warning,
      )}
      data-node-id={id}
      aria-label={t('card.label', { title, type: type?.displayName ?? data.nodeType })}
    >
      {hasInput(data.nodeType) ? (
        <Handle type="target" position={Position.Left} id={inputPort(type).name} className={styles.handle} />
      ) : null}
      <div className={styles.header}>
        <span>{title}</span>
        <span className={styles.type} translate="no">
          {id}
        </span>
      </div>
      {type ? null : (
        <div className={mergeClasses(styles.lines, styles.unknown)}>{t('card.unknown', { type: data.nodeType })}</div>
      )}
      {lines.length > 0 ? (
        <ul className={styles.lines}>
          {lines.map((line) => (
            <li key={line.text} className={styles.line} translate={line.data ? 'no' : undefined}>
              {line.text}
            </li>
          ))}
        </ul>
      ) : null}
      <RunBadge id={id} />
      <Outputs ports={ports} />
    </div>
  );
});

/**
 * A container (Loop, Iteration, Parallel): its body's nodes are its children and cannot leave it. It is dragged by its
 * header alone, as its children cover the rest of it, and its children keep clear of the header.
 */
export const ContainerCard = memo(function ContainerCard({ id, data, selected }: NodeProps<StepNode>) {
  renderProbe.count(id);
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const type = useCanvas((state) => state.catalogue.get(data.nodeType));
  const { connecting, focused, severity } = useCardState(id);
  const ports = useMemo(() => outputPorts(type, data.config), [type, data.config]);
  const title = data.name ?? type?.displayName ?? data.nodeType;

  return (
    <div
      className={mergeClasses(
        styles.container,
        selected && styles.selected,
        focused && styles.focused,
        connecting && styles.connecting,
        severity === 'error' && styles.error,
        severity === 'warning' && styles.warning,
      )}
      data-node-id={id}
      aria-label={t('card.container', { title })}
    >
      <Handle type="target" position={Position.Left} id={inputPort(type).name} className={styles.handle} />
      <div className={mergeClasses(styles.containerHeader, dragHandleClass)}>
        <span>{title}</span>
        <span className={styles.type} translate="no">
          {id}
        </span>
      </div>
      <RunBadge id={id} />
      <Outputs ports={ports} />
    </div>
  );
});
