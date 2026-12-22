import { Badge, Text, makeStyles, mergeClasses, tokens } from '@fluentui/react-components';
import { useTranslation } from 'react-i18next';

import type { RunEvent, RunTrace } from '@/api/agentRuns';

const useStyles = makeStyles({
  tree: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    margin: 0,
    padding: 0,
    listStyle: 'none',
  },
  node: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXXS,
    padding: tokens.spacingHorizontalS,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  failed: { borderLeftColor: tokens.colorPaletteRedBorder2, borderLeftWidth: '4px' },
  header: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  detail: {
    fontFamily: tokens.fontFamilyMonospace,
    fontSize: tokens.fontSizeBase200,
    whiteSpace: 'pre-wrap',
    margin: 0,
  },
  tools: { margin: 0, paddingLeft: tokens.spacingHorizontalL },
  error: { color: tokens.colorPaletteRedForeground1 },
});

/** A tool a node called, summarised. */
export interface TracedTool {
  readonly name: string;
  readonly arguments: string;
  readonly result?: string | undefined;
}

/** One node of a run's trace: where it ended, how long it took, what it read and wrote, its tools and its failure. */
export interface TracedNode {
  readonly nodeId: string;
  readonly status: 'running' | 'completed' | 'failed' | 'waiting';
  readonly durationMs?: number | undefined;
  readonly tokens?: number | undefined;
  readonly port?: string | undefined;
  readonly inputs?: string | undefined;
  readonly outputs?: string | undefined;
  readonly error?: string | undefined;
  readonly tools: readonly TracedTool[];
}

type Json = Record<string, unknown>;

const summaryLimit = 160;

/** A value in a line or a few: text as it is, anything else as JSON, cut to a length a panel shows. */
export function summarise(value: unknown): string {
  const text = typeof value === 'string' ? value : JSON.stringify(value ?? null);
  return text.length > summaryLimit ? `${text.slice(0, summaryLimit)}…` : text;
}

function objectOf(value: unknown): Json {
  return typeof value === 'object' && value !== null && !Array.isArray(value) ? (value as Json) : {};
}

function numberOf(value: unknown): number | undefined {
  return typeof value === 'number'
    ? value
    : typeof value === 'string' && value !== '' && !Number.isNaN(Number(value))
      ? Number(value)
      : undefined;
}

/**
 * The trace of a run (FR-AGT-041) as a list of its nodes in the order they began: from its events, and, when the
 * server's trace is given, the summaries of each node's resolved inputs and outputs that it carries.
 */
export function traceOf(events: readonly RunEvent[], trace?: RunTrace): TracedNode[] {
  const nodes = new Map<string, TracedNode>();
  const calls = new Map<string, { nodeId: string; index: number }>();
  const update = (id: string, change: (node: TracedNode) => TracedNode) => {
    nodes.set(id, change(nodes.get(id) ?? { nodeId: id, status: 'running', tools: [] }));
  };

  for (const event of events) {
    const data = objectOf(event.data);
    const id = event.nodeId ?? (typeof data.nodeId === 'string' ? data.nodeId : undefined);
    if (!id) {
      continue;
    }

    switch (event.type) {
      case 'node.started':
        update(id, (node) => ({ ...node, status: 'running' }));
        break;
      case 'node.completed': {
        const usage = objectOf(data.usage);
        const tokens = (numberOf(usage.inputTokens) ?? 0) + (numberOf(usage.outputTokens) ?? 0);
        const duration = numberOf(data.durationMs);
        update(id, (node) => ({
          ...node,
          status: 'completed',
          ...(duration === undefined ? {} : { durationMs: duration }),
          ...(tokens > 0 ? { tokens } : {}),
          ...(typeof data.port === 'string' ? { port: data.port } : {}),
        }));
        break;
      }
      case 'node.failed': {
        const duration = numberOf(data.durationMs);
        update(id, (node) => ({
          ...node,
          status: 'failed',
          error: [data.code, data.message].filter((part) => typeof part === 'string').join(': '),
          ...(duration === undefined ? {} : { durationMs: duration }),
        }));
        break;
      }
      case 'input.requested':
      case 'approval.requested':
        update(id, (node) => ({ ...node, status: 'waiting' }));
        break;
      case 'tool.started':
        update(id, (node) => {
          calls.set(String(data.callId), { nodeId: id, index: node.tools.length });
          return {
            ...node,
            tools: [
              ...node.tools,
              { name: typeof data.name === 'string' ? data.name : '', arguments: summarise(data.arguments) },
            ],
          };
        });
        break;
      case 'tool.completed': {
        const call = calls.get(String(data.callId));
        if (call) {
          update(call.nodeId, (node) => ({
            ...node,
            tools: node.tools.map((tool, index) =>
              index === call.index ? { ...tool, result: summarise(data.result) } : tool,
            ),
          }));
        }
        break;
      }
      default:
        break;
    }
  }

  const statuses: Readonly<Record<string, TracedNode['status']>> = {
    running: 'running',
    waiting: 'waiting',
    completed: 'completed',
    failed: 'failed',
  };
  for (const entry of trace?.nodes ?? []) {
    const seen = nodes.has(entry.nodeId);
    update(entry.nodeId, (node) => ({
      ...node,
      // A node the events did not tell of, as in a past run's trace, takes the trace's state.
      ...(seen ? {} : { status: statuses[entry.status] ?? 'running' }),
      ...(entry.inputs ? { inputs: entry.inputs } : {}),
      ...(entry.outputs ? { outputs: entry.outputs } : {}),
      ...(node.error === undefined && entry.error ? { error: summarise(entry.error), status: 'failed' as const } : {}),
      ...(node.durationMs === undefined && numberOf(entry.durationMs) !== undefined
        ? { durationMs: numberOf(entry.durationMs) }
        : {}),
    }));
  }

  return [...nodes.values()];
}

/**
 * The trace of a run (FR-AGT-041): each node it activated with its state, duration and tokens, the summaries of what it
 * read and wrote, the tools it called with their arguments and results, and a failed node marked with its error.
 */
export function TracePanel({ events, trace }: { readonly events: readonly RunEvent[]; readonly trace?: RunTrace }) {
  const styles = useStyles();
  const { t } = useTranslation('agents');
  const nodes = traceOf(events, trace);
  if (nodes.length === 0) {
    return <Text>{t('trace.empty')}</Text>;
  }

  return (
    <ol className={styles.tree} aria-label={t('trace.title')}>
      {nodes.map((node) => (
        <li
          key={node.nodeId}
          className={mergeClasses(styles.node, node.status === 'failed' && styles.failed)}
          aria-label={t('trace.node', { node: node.nodeId, status: t(`trace.status.${node.status}`) })}
        >
          <div className={styles.header}>
            <Text weight="semibold">{node.nodeId}</Text>
            <Badge
              color={node.status === 'failed' ? 'danger' : node.status === 'completed' ? 'success' : 'informative'}
            >
              {t(`trace.status.${node.status}`)}
            </Badge>
            {node.durationMs === undefined ? null : (
              <Text>{t('trace.duration', { ms: String(Math.round(node.durationMs)) })}</Text>
            )}
            {node.tokens === undefined ? null : <Text>{t('trace.tokens', { count: node.tokens })}</Text>}
            {node.port ? <Text>{t('trace.port', { port: node.port })}</Text> : null}
          </div>
          {node.inputs ? <pre className={styles.detail}>{t('trace.inputs', { value: node.inputs })}</pre> : null}
          {node.outputs ? <pre className={styles.detail}>{t('trace.outputs', { value: node.outputs })}</pre> : null}
          {node.tools.length > 0 ? (
            <ul className={styles.tools} aria-label={t('trace.tools')}>
              {node.tools.map((tool, index) => (
                <li key={`${tool.name}-${String(index)}`} className={styles.detail}>
                  {t('trace.call', { name: tool.name, arguments: tool.arguments })}
                  {tool.result === undefined ? null : ` → ${tool.result}`}
                </li>
              ))}
            </ul>
          ) : null}
          {node.error ? (
            <Text className={styles.error} role="alert">
              {node.error}
            </Text>
          ) : null}
        </li>
      ))}
    </ol>
  );
}
