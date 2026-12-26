// A node on the canvas (design 12, section 6.4): its icon, name, type and a summary of its key setting; its ports; and badges: findings,
// "waits for a person", a type the workspace cannot use. While a connection is drawn, each handle is marked by the verdict it would get:
// fitting handles grow, others dim and carry the refusal as their title (L10, section 6.3). A model's estimated price for a typical call
// (STU-CNV-8), and after a test run each node's outcome, time and cost (the overlay of design 12, section 6.4).
import { Handle, Position, useConnection, type NodeProps } from '@xyflow/react';
import {
  BotRegular, BranchRegular, ChatRegular, CodeRegular, DatabaseRegular, ErrorCircleRegular, GlobeRegular, HourglassHalfRegular, PersonRegular,
  PlayRegular, PlugConnectedRegular, SearchRegular, ShieldRegular, WarningRegular, ArrowRepeatAllRegular, TextBulletListSquareRegular, CheckmarkCircleRegular, DismissCircleRegular, ArrowSyncCircleRegular,
  MoneyRegular, TimerRegular, type FluentIcon,
} from '@fluentui/react-icons';
import { memo, useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import type { TextKey } from '@/i18n/i18n';
import { formatCurrency, formatDuration } from '@/lib/format';
import { makeStyles, mergeClasses, Text, tokens } from '@/ui/primitives';
import { hint, outputPorts, visualType } from './catalogue';
import { defaultPort } from './document';
import type { StepNode } from './serializer';
import { useCanvas } from './store';

const icons: Record<string, FluentIcon> = {
  play: PlayRegular, bot: BotRegular, branch: BranchRegular, person: PersonRegular, globe: GlobeRegular, chat: ChatRegular, variable: TextBulletListSquareRegular,
  loop: ArrowRepeatAllRegular, database: DatabaseRegular, code: CodeRegular, search: SearchRegular, tools: PlugConnectedRegular, guardrails: ShieldRegular,
};

const sides: Record<string, Position> = { left: Position.Left, right: Position.Right, top: Position.Top, bottom: Position.Bottom };

const useStyles = makeStyles({
  card: {
    minWidth: '180px', maxWidth: '240px', padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`, borderRadius: tokens.borderRadiusLarge,
    backgroundColor: tokens.colorNeutralBackground1, border: `1px solid ${tokens.colorNeutralStroke1}`, boxShadow: tokens.shadow4,
    display: 'grid', gap: tokens.spacingVerticalXXS,
  },
  hub: { minWidth: '220px', border: `2px solid ${tokens.colorBrandStroke1}` },
  selected: { border: `2px solid ${tokens.colorBrandStroke1}`, boxShadow: tokens.shadow8 },
  focused: { outline: `2px solid ${tokens.colorStrokeFocus2}`, outlineOffset: '2px' },
  error: { border: `2px solid ${tokens.colorPaletteRedBorder2}` },
  head: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, minWidth: 0 },
  icon: { fontSize: '20px', color: tokens.colorBrandForeground1, flexShrink: 0 },
  name: { overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' },
  muted: { color: tokens.colorNeutralForeground3, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' },
  badges: { display: 'flex', gap: tokens.spacingHorizontalXS, flexWrap: 'wrap' },
  badge: { display: 'inline-flex', alignItems: 'center', gap: '2px', fontSize: tokens.fontSizeBase100 },
  bad: { color: tokens.colorPaletteRedForeground1 },
  warn: { color: tokens.colorPaletteMarigoldForeground2 },
  ports: { display: 'grid', justifyItems: 'end', gap: tokens.spacingVerticalXXS, marginBlockStart: tokens.spacingVerticalXXS },
  port: { position: 'relative', fontSize: tokens.fontSizeBase100, color: tokens.colorNeutralForeground3, paddingInlineEnd: tokens.spacingHorizontalS },
  handle: { width: '10px', height: '10px', backgroundColor: tokens.colorNeutralForeground3, border: `2px solid ${tokens.colorNeutralBackground1}` },
  fits: { width: '16px', height: '16px', backgroundColor: tokens.colorPaletteGreenForeground1 },
  refused: { opacity: 0.35 },
  running: { border: `2px dashed ${tokens.colorBrandStroke1}` },
  succeeded: { border: `2px solid ${tokens.colorPaletteGreenBorder2}` },
  failed: { border: `2px solid ${tokens.colorPaletteRedBorder2}` },
  good: { color: tokens.colorPaletteGreenForeground1 },
});

function summaryOf(config: Record<string, unknown> | undefined): string | undefined {
  for (const [key, value] of Object.entries(config ?? {})) {
    if (key === 'onError') continue;
    if (typeof value === 'string' && value.trim() !== '') return value.length > 48 ? `${value.slice(0, 47)}…` : value;
  }
  return undefined;
}

function NodeCardImpl({ id, data, selected }: NodeProps<StepNode>) {
  const { t } = useTranslation();
  const styles = useStyles();
  const node = data.node;
  const descriptor = useCanvas((s) => s.catalogue.get(node.type));
  const focused = useCanvas((s) => s.focused === id);
  // The whole list is selected (a stable reference) and filtered here: a selector that builds a new array each time never settles.
  const allFindings = useCanvas((s) => s.findings);
  const findings = useMemo(() => allFindings.filter((f) => f.nodeId === id), [allFindings, id]);
  const check = useCanvas((s) => s.check);
  const run = useCanvas((s) => s.overlay[id]);
  const estimate = useCanvas((s) => s.estimates[id]);
  const connection = useConnection();
  const role = visualType(descriptor);
  const Icon = icons[hint(descriptor, 'icon') ?? ''] ?? (role === 'hub' ? BotRegular : PlugConnectedRegular);
  const errors = findings.filter((f) => f.severity === 'error').length;
  const warnings = findings.filter((f) => f.severity === 'warning').length;
  const ports = role === 'attachment' ? [] : outputPorts(descriptor, node.config);

  // A connection being drawn from another node: would it fit here?
  let targetClass: string | undefined;
  let refusal: TextKey | undefined;
  if (connection.inProgress && connection.fromNode.id !== id) {
    const v = check({ source: connection.fromNode.id, sourcePort: connection.fromHandle?.id ?? defaultPort, target: id });
    targetClass = v.ok ? styles.fits : styles.refused;
    if (!v.ok) refusal = v.reason;
  }

  return (
    <div className={mergeClasses(styles.card, role === 'hub' && styles.hub, selected && styles.selected, errors > 0 && styles.error, run && styles[run.status], focused && styles.focused)}
      data-node-id={id} data-run={run?.status} aria-label={t('canvas.nodeLabel', { name: node.name ?? node.id, type: descriptor?.displayName ?? node.type })}>
      {(descriptor?.inputs.length ?? 0) > 0 && (
        <Handle type="target" position={Position.Left} {...(role === 'hub' ? {} : { id: 'in' })}
          className={mergeClasses(styles.handle, targetClass)} {...(refusal ? { title: t(refusal) } : {})} />
      )}
      <div className={styles.head}>
        <Icon className={styles.icon} aria-hidden />
        <Text weight="semibold" className={styles.name}>{node.name ?? node.id}</Text>
      </div>
      <Text size={200} className={styles.muted}>{descriptor?.displayName ?? t('canvas.unknownType', { type: node.type })}</Text>
      {summaryOf(node.config) !== undefined && <Text size={200} className={styles.muted}>{summaryOf(node.config)}</Text>}
      <div className={styles.badges}>
        {errors > 0 && <span className={mergeClasses(styles.badge, styles.bad)}><ErrorCircleRegular aria-hidden />{t('canvas.errors', { count: errors })}</span>}
        {warnings > 0 && <span className={mergeClasses(styles.badge, styles.warn)}><WarningRegular aria-hidden />{t('canvas.warnings', { count: warnings })}</span>}
        {(descriptor?.requestPorts.length ?? 0) > 0 && <span className={styles.badge}><HourglassHalfRegular aria-hidden />{t('canvas.waitsForPerson')}</span>}
        {descriptor && !descriptor.enabled && <span className={mergeClasses(styles.badge, styles.warn)}><WarningRegular aria-hidden />{t('canvas.notAvailable')}</span>}
        {estimate && !run && <span className={styles.badge}><MoneyRegular aria-hidden />{t('canvas.estimate', { cost: formatCurrency(estimate.cost, estimate.currency) })}</span>}
      </div>
      {run && (
        <div className={styles.badges} aria-label={t('canvas.overlay.label')}>
          <span className={mergeClasses(styles.badge, run.status === 'failed' ? styles.bad : run.status === 'succeeded' ? styles.good : undefined)}>
            {run.status === 'running' ? <ArrowSyncCircleRegular aria-hidden /> : run.status === 'failed' ? <DismissCircleRegular aria-hidden /> : <CheckmarkCircleRegular aria-hidden />}
            {t(`canvas.overlay.${run.status}`)}
          </span>
          {run.durationMs !== undefined && <span className={styles.badge}><TimerRegular aria-hidden />{formatDuration(run.durationMs)}</span>}
          {run.usage?.cost !== undefined && <span className={styles.badge}><MoneyRegular aria-hidden />{formatCurrency(run.usage.cost, run.usage.currency ?? estimate?.currency ?? 'GBP')}</span>}
        </div>
      )}
      {role === 'attachment' && (
        <Handle type="source" id="attach" position={sides[hint(descriptor, 'side') === 'right' ? 'left' : hint(descriptor, 'side') === 'left' ? 'right' : hint(descriptor, 'side') === 'top' ? 'bottom' : 'top'] ?? Position.Left}
          className={styles.handle} />
      )}
      {ports.length === 1 && ports[0] === defaultPort ? (
        <Handle type="source" id={defaultPort} position={Position.Right} className={styles.handle} />
      ) : ports.length > 0 && (
        <div className={styles.ports}>
          {ports.map((p) => (
            <span key={p} className={styles.port}>
              {p}
              <Handle type="source" id={p} position={Position.Right} className={styles.handle} style={{ top: '50%' }} />
            </span>
          ))}
        </div>
      )}
    </div>
  );
}

export const NodeCard = memo(NodeCardImpl);

export const nodeTypes = { step: NodeCard, container: NodeCard, hub: NodeCard, attachment: NodeCard, member: NodeCard };
