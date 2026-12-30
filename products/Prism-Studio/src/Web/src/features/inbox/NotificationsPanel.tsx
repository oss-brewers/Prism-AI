// The bell's panel (design 12, section 4.1; T11.2): the person's notifications, newest first. One is their own record that an inbox item was
// for them (by name, through a group or through their role): unread until they have seen it, and marked once the item no longer waits. Each
// leads to its item in the inbox while it waits, and to its run afterwards; opening one marks it read. Loaded when the bell first opens, so
// that the shell's chunk carries only the bell and its count.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertRegular, CheckmarkRegular } from '@fluentui/react-icons';
import { useEffect, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink } from 'react-router';
import { api } from '@/api/client';
import { asNotificationList, kindOf, notificationsKey, notificationsQuery, type Notification } from '@/api/notifications';
import { formatDateTime, formatRelative } from '@/lib/format';
import { Button, Caption1, Divider, makeStyles, mergeClasses, Subtitle2, Text, tokens, Tooltip } from '@/ui/primitives';
import { EmptyState, ErrorState, SkeletonRows } from '@/ui/States';

const useStyles = makeStyles({
  root: { display: 'grid', gap: tokens.spacingVerticalS, width: 'min(380px, 86vw)', outlineStyle: 'none' },
  head: { display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: tokens.spacingHorizontalS },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: '2px', maxHeight: '420px', overflowY: 'auto' },
  item: { display: 'flex', alignItems: 'start', gap: tokens.spacingHorizontalS, padding: tokens.spacingHorizontalS, borderRadius: tokens.borderRadiusMedium },
  unread: { backgroundColor: tokens.colorNeutralBackground1Selected },
  // The mark of an unread notification: a shape beside the word that says so, never colour alone.
  dot: { width: '8px', height: '8px', marginBlockStart: '6px', borderRadius: tokens.borderRadiusCircular, flexShrink: 0, backgroundColor: tokens.colorCompoundBrandBackground },
  read: { backgroundColor: 'transparent' },
  text: { display: 'grid', minWidth: 0, flexGrow: 1 },
  link: { color: tokens.colorNeutralForeground1, textDecorationLine: 'none', overflowWrap: 'anywhere', ':hover': { textDecorationLine: 'underline' } },
  strong: { fontWeight: tokens.fontWeightSemibold },
  muted: { color: tokens.colorNeutralForeground3 },
  foot: { display: 'flex', justifyContent: 'space-between', gap: tokens.spacingHorizontalM, flexWrap: 'wrap' },
});

/** Where a notification leads: its item in the inbox while it waits, its run once it no longer does. */
export function hrefOf(workspace: string, notification: Notification): string {
  return notification.done === true
    ? `/w/${workspace}/runs/${encodeURIComponent(notification.runId)}`
    : `/w/${workspace}/inbox?item=${encodeURIComponent(notification.item)}`;
}

export default function NotificationsPanel({ workspace, onClose }: { workspace: string; onClose: () => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  // Read again each time the panel opens: an item decided since the last poll no longer waits.
  const list = useQuery({ ...notificationsQuery(workspace), refetchOnMount: 'always' });
  const read = useMutation({
    mutationFn: async (ids: string[] | null) => asNotificationList(
      (await api.POST('/api/v1/workspaces/{workspace}/notifications:read', { params: { path: { workspace } }, body: ids === null ? {} : { ids } })).data),
    onSuccess: (page) => client.setQueryData(notificationsKey(workspace), page),
  });
  const items = list.data?.items ?? [];
  const anyUnread = items.some((n) => !n.readAt);
  // The panel arrives after the bell has opened: focus moves into it then, so that the keyboard and a screen reader are in the panel.
  const root = useRef<HTMLDivElement>(null);
  useEffect(() => { root.current?.focus(); }, []);

  return (
    <div className={styles.root} ref={root} tabIndex={-1}>
      <div className={styles.head}>
        <Subtitle2 as="h2">{t('notifications.title')}</Subtitle2>
        <Button size="small" appearance="subtle" icon={<CheckmarkRegular />} disabled={!anyUnread || read.isPending} onClick={() => read.mutate(null)}>{t('notifications.markAllRead')}</Button>
      </div>
      {list.isPending ? <SkeletonRows rows={3} label={t('app.loading')} />
        : list.error ? <ErrorState error={list.error} onRetry={() => void list.refetch()} compact />
          : items.length === 0 ? <EmptyState icon={AlertRegular} title={t('notifications.none')} body={t('notifications.noneBody')} compact />
            : (
              <ul className={styles.list} aria-label={t('notifications.title')}>
                {items.map((n) => {
                  const unread = !n.readAt;
                  return (
                    <li key={n.id} className={mergeClasses(styles.item, unread && styles.unread)}>
                      <span className={mergeClasses(styles.dot, !unread && styles.read)} aria-hidden />
                      <span className={styles.text}>
                        <RouterLink to={hrefOf(workspace, n)} className={mergeClasses(styles.link, unread && styles.strong)}
                          onClick={() => { if (unread) read.mutate([n.id]); onClose(); }}>
                          {n.title}
                        </RouterLink>
                        <Caption1 className={styles.muted}>
                          {[unread ? t('notifications.unread') : null, t(`inbox.kind.${kindOf(n)}`), n.done === true ? t('notifications.done') : null].filter(Boolean).join(' · ')}
                          {' · '}<span title={formatDateTime(n.createdAt)}>{formatRelative(n.createdAt)}</span>
                        </Caption1>
                      </span>
                      {unread && (
                        <Tooltip content={t('notifications.markRead', { title: n.title })} relationship="label">
                          <Button size="small" appearance="subtle" icon={<CheckmarkRegular />} disabled={read.isPending} onClick={() => read.mutate([n.id])} />
                        </Tooltip>
                      )}
                    </li>
                  );
                })}
              </ul>
            )}
      {read.error && <ErrorState error={read.error} compact />}
      <Divider />
      <div className={styles.foot}>
        <RouterLink to={`/w/${workspace}/inbox`} onClick={onClose}><Text>{t('notifications.openInbox')}</Text></RouterLink>
        <RouterLink to="/me#notifications" onClick={onClose}><Text>{t('notifications.settings')}</Text></RouterLink>
      </div>
    </div>
  );
}
