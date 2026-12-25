// One map from a state to its icon, word and colour (design 12, sections 5.5 and 11; P1, P9): the same state has the same badge on every
// screen, and the word is always there, so that colour is never the only signal.
import { Badge, makeStyles, tokens } from '@fluentui/react-components';
import {
  ArrowSyncCircleRegular, CheckmarkCircleRegular, CircleRegular, ClockRegular, DismissCircleRegular, EditRegular, ErrorCircleRegular,
  HourglassHalfRegular, LiveRegular, PauseCircleRegular, PlugDisconnectedRegular, ProhibitedRegular, SaveRegular, WarningRegular,
  type FluentIcon,
} from '@fluentui/react-icons';
import { useTranslation } from 'react-i18next';
import type { TextKey } from '@/i18n/i18n';

export type Tone = 'neutral' | 'informative' | 'success' | 'warning' | 'danger';

export type Status =
  | 'draft' | 'unsaved' | 'saving' | 'saved' | 'conflict' | 'offline' | 'live' | 'enabled' | 'disabled'
  | 'queued' | 'running' | 'waiting' | 'succeeded' | 'failed' | 'cancelled' | 'expired'
  | 'provisioning' | 'active' | 'suspended' | 'deleting' | 'healthy' | 'degraded' | 'unhealthy' | 'notInEffect';

interface Visual {
  text: TextKey;
  tone: Tone;
  icon: FluentIcon;
}

export const statusVisuals: Readonly<Record<Status, Visual>> = {
  draft: { text: 'status.draft', tone: 'neutral', icon: EditRegular },
  unsaved: { text: 'status.unsaved', tone: 'neutral', icon: CircleRegular },
  saving: { text: 'status.saving', tone: 'informative', icon: ArrowSyncCircleRegular },
  saved: { text: 'status.saved', tone: 'success', icon: SaveRegular },
  conflict: { text: 'status.conflict', tone: 'danger', icon: ErrorCircleRegular },
  offline: { text: 'status.offline', tone: 'warning', icon: PlugDisconnectedRegular },
  live: { text: 'status.live', tone: 'success', icon: LiveRegular },
  enabled: { text: 'status.enabled', tone: 'success', icon: CheckmarkCircleRegular },
  disabled: { text: 'status.disabled', tone: 'neutral', icon: ProhibitedRegular },
  queued: { text: 'status.queued', tone: 'neutral', icon: ClockRegular },
  running: { text: 'status.running', tone: 'informative', icon: ArrowSyncCircleRegular },
  waiting: { text: 'status.waiting', tone: 'warning', icon: HourglassHalfRegular },
  succeeded: { text: 'status.succeeded', tone: 'success', icon: CheckmarkCircleRegular },
  failed: { text: 'status.failed', tone: 'danger', icon: DismissCircleRegular },
  cancelled: { text: 'status.cancelled', tone: 'neutral', icon: ProhibitedRegular },
  expired: { text: 'status.expired', tone: 'neutral', icon: ClockRegular },
  provisioning: { text: 'status.provisioning', tone: 'informative', icon: ArrowSyncCircleRegular },
  active: { text: 'status.active', tone: 'success', icon: CheckmarkCircleRegular },
  suspended: { text: 'status.suspended', tone: 'warning', icon: PauseCircleRegular },
  deleting: { text: 'status.deleting', tone: 'danger', icon: ArrowSyncCircleRegular },
  healthy: { text: 'status.healthy', tone: 'success', icon: CheckmarkCircleRegular },
  degraded: { text: 'status.degraded', tone: 'warning', icon: WarningRegular },
  unhealthy: { text: 'status.unhealthy', tone: 'danger', icon: ErrorCircleRegular },
  notInEffect: { text: 'status.notInEffect', tone: 'warning', icon: WarningRegular },
};

const badgeColour: Record<Tone, 'informative' | 'brand' | 'success' | 'warning' | 'danger'> = {
  neutral: 'informative',
  informative: 'brand',
  success: 'success',
  warning: 'warning',
  danger: 'danger',
};

/** A run's or a component's word from the server, as a status the map knows. */
export function asStatus(value: string | undefined): Status | undefined {
  if (value === undefined) return undefined;
  const aliases: Record<string, Status> = { completed: 'succeeded', complete: 'succeeded', error: 'failed', canceled: 'cancelled', suspended: 'suspended', idle: 'saved' };
  if (value in statusVisuals) return value as Status;
  return aliases[value];
}

const useStyles = makeStyles({
  badge: { gap: tokens.spacingHorizontalXXS, flexShrink: 0 },
});

export function StatusBadge({ status, label }: { status: Status; /** Overrides the word, keeping icon and colour. */ label?: string | undefined }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const visual = statusVisuals[status];
  const Icon = visual.icon;
  return (
    <Badge appearance="tint" color={badgeColour[visual.tone]} icon={<Icon aria-hidden />} className={styles.badge} data-status={status}>
      {label ?? t(visual.text)}
    </Badge>
  );
}
