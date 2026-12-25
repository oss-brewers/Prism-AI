// The states every screen designs (design 12, sections 5.1, 7 and 8): empty, loading and failed. An empty list says what it is for and offers
// the action that fills it; loading shows skeletons the shape of the content after 150 ms; a failure says what failed in plain words, offers
// the next step, and keeps the trace identifier behind "Details" (P6, STU-UX-5).
import { Button, Caption1, Link, makeStyles, Skeleton, SkeletonItem, Subtitle2, Text, tokens } from '@fluentui/react-components';
import { ChevronDownRegular, ChevronRightRegular, CopyRegular, ErrorCircleRegular, type FluentIcon } from '@fluentui/react-icons';
import { useEffect, useId, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { describeProblem, type NextStep } from '@/lib/problemMessages';
import type { TextKey } from '@/i18n/i18n';

export const skeletonDelayMs = 150;

/** True once `active` has held for `ms`; so that a fast answer shows no skeleton at all. */
export function useDelayed(active: boolean, ms = skeletonDelayMs): boolean {
  const [shown, setShown] = useState(false);
  useEffect(() => {
    if (!active) return undefined;
    const timer = setTimeout(() => setShown(true), ms);
    return () => {
      clearTimeout(timer);
      setShown(false);
    };
  }, [active, ms]);
  return active && shown;
}

const useStyles = makeStyles({
  state: {
    display: 'flex', flexDirection: 'column', alignItems: 'center', textAlign: 'center', gap: tokens.spacingVerticalM,
    padding: `${tokens.spacingVerticalXXXL} ${tokens.spacingHorizontalXL}`, maxWidth: '72ch', marginInline: 'auto',
  },
  compact: { padding: tokens.spacingVerticalL, alignItems: 'flex-start', textAlign: 'start', marginInline: 0 },
  icon: { fontSize: '48px', color: tokens.colorNeutralForeground3 },
  errorIcon: { fontSize: '32px', color: tokens.colorPaletteRedForeground1 },
  body: { color: tokens.colorNeutralForeground2 },
  actions: { display: 'flex', gap: tokens.spacingHorizontalS, flexWrap: 'wrap', justifyContent: 'center' },
  details: { display: 'grid', gap: tokens.spacingVerticalXS, justifyItems: 'start', fontFamily: tokens.fontFamilyMonospace },
  skeletonRow: { display: 'grid', gridTemplateColumns: '2fr 1fr 1fr', gap: tokens.spacingHorizontalL, alignItems: 'center' },
  skeleton: { display: 'grid', gap: tokens.spacingVerticalS },
});

export interface EmptyStateProps {
  icon?: FluentIcon;
  title: string;
  body?: string;
  /** The action that fills what is empty. */
  action?: ReactNode;
  compact?: boolean;
}

export function EmptyState({ icon: Icon, title, body, action, compact = false }: EmptyStateProps) {
  const styles = useStyles();
  return (
    <div className={compact ? `${styles.state} ${styles.compact}` : styles.state} data-state="empty">
      {Icon && <Icon className={styles.icon} aria-hidden />}
      <Subtitle2 as="h2">{title}</Subtitle2>
      {body !== undefined && <Text className={styles.body}>{body}</Text>}
      {action !== undefined && <div className={styles.actions}>{action}</div>}
    </div>
  );
}

const stepAction: Partial<Record<NextStep, TextKey>> = {
  retry: 'common.retry',
  wait: 'common.retry',
  reload: 'common.reload',
  review: 'problem.action.review',
  showDecision: 'problem.action.showDecision',
};

const stepHint: Partial<Record<NextStep, TextKey>> = {
  askAdmin: 'problem.hint.askAdmin',
  openPolicy: 'problem.hint.openPolicy',
  contactBuilder: 'problem.hint.contactBuilder',
};

export interface ErrorStateProps {
  error: unknown;
  /** Retry, reload or review: whatever the step offers. Without it the step's button is not shown. */
  onRetry?: () => void;
  compact?: boolean;
}

export function ErrorState({ error, onRetry, compact = false }: ErrorStateProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const described = describeProblem(error);
  const [open, setOpen] = useState(false);
  const [copied, setCopied] = useState(false);
  const detailsId = useId();
  // The countdown of a rate limit, started again for each new error.
  const [countdown, setCountdown] = useState({ for: error, remaining: described.retryAfterSeconds ?? 0 });
  if (countdown.for !== error) setCountdown({ for: error, remaining: described.retryAfterSeconds ?? 0 });
  const remaining = countdown.for === error ? countdown.remaining : (described.retryAfterSeconds ?? 0);
  useEffect(() => {
    if (remaining <= 0) return undefined;
    const timer = setTimeout(() => setCountdown((c) => ({ ...c, remaining: c.remaining - 1 })), 1000);
    return () => clearTimeout(timer);
  }, [remaining]);

  const sentence = described.text === null
    ? (described.detail ?? t('problem.internal'))
    : t(described.text, { ...described.values, n: remaining > 0 ? remaining : (described.values.n ?? 0) });
  const actionKey = stepAction[described.step];
  const hintKey = stepHint[described.step];
  const signIn = described.step === 'signIn';
  const copyText = [described.code, described.traceId].filter(Boolean).join(' · ');

  return (
    <div className={compact ? `${styles.state} ${styles.compact}` : styles.state} role="alert" data-state="error" data-code={described.code}>
      <ErrorCircleRegular className={styles.errorIcon} aria-hidden />
      <Text weight="semibold">{sentence}</Text>
      {hintKey !== undefined && <Text className={styles.body}>{t(hintKey, described.values)}</Text>}
      <div className={styles.actions}>
        {signIn && (
          <Link href={`/sign-in?return=${encodeURIComponent(window.location.pathname + window.location.search)}`}>{t('problem.action.signIn')}</Link>
        )}
        {actionKey !== undefined && onRetry !== undefined && (
          <Button appearance="primary" onClick={onRetry} disabled={remaining > 0}>
            {remaining > 0 ? t('problem.action.retryIn', { n: remaining }) : t(actionKey)}
          </Button>
        )}
        <Button appearance="subtle" icon={open ? <ChevronDownRegular /> : <ChevronRightRegular />} aria-expanded={open} aria-controls={detailsId}
          onClick={() => setOpen((o) => !o)}>
          {t('common.details')}
        </Button>
      </div>
      {open && (
        <div id={detailsId} className={styles.details}>
          <Caption1>{t('problem.code', { code: described.code })}</Caption1>
          {described.traceId !== undefined && <Caption1>{t('problem.trace', { trace: described.traceId })}</Caption1>}
          <Button size="small" icon={<CopyRegular />} onClick={() => {
            void navigator.clipboard?.writeText(copyText).then(() => setCopied(true), () => setCopied(false));
          }}>
            {copied ? t('common.copied') : t('problem.copyDetails')}
          </Button>
        </div>
      )}
    </div>
  );
}

/** Rows the height of real rows, for a list that is loading (design 12, section 5.1). */
export function SkeletonRows({ rows = 5, label }: { rows?: number; label: string }) {
  const styles = useStyles();
  return (
    <Skeleton aria-label={label} className={styles.skeleton} data-state="loading">
      {Array.from({ length: rows }, (_, i) => (
        <div key={i} className={styles.skeletonRow}>
          <SkeletonItem size={16} />
          <SkeletonItem size={16} />
          <SkeletonItem size={16} />
        </div>
      ))}
    </Skeleton>
  );
}

/** A block of lines, for a detail or a card that is loading. */
export function SkeletonBlock({ lines = 3, label }: { lines?: number; label: string }) {
  const styles = useStyles();
  return (
    <Skeleton aria-label={label} className={styles.skeleton} data-state="loading">
      {Array.from({ length: lines }, (_, i) => <SkeletonItem key={i} size={16} />)}
    </Skeleton>
  );
}

/** Loading, failed or there: a part of a page that loads on its own and fails in place (design 12, section 7, "Partial"). */
export function Loadable<T>({ query, loadingLabel, children, lines = 3 }: {
  query: { isPending: boolean; isError: boolean; error: unknown; data: T | undefined; refetch: () => unknown };
  loadingLabel: string;
  lines?: number;
  children: (data: T) => ReactNode;
}) {
  const showSkeleton = useDelayed(query.isPending);
  if (query.isError) return <ErrorState error={query.error} onRetry={() => void query.refetch()} compact />;
  if (query.data === undefined) return showSkeleton ? <SkeletonBlock lines={lines} label={loadingLabel} /> : null;
  return <>{children(query.data)}</>;
}
