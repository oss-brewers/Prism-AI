// A person's notifications (T11.2): one for each inbox item that waits, or waited, for them, by name, through a group or through their role.
// They differ from the inbox: the inbox lists what waits now for anyone the person may see; a notification is the person's own record that an
// item was for them, read or not, and whether it still waits. Whether Studio also tells them by email is their choice in each workspace.
import { api } from './client';
import { key, type QueryKey } from './keys';
import type { components } from './schema.gen';

export type Notification = components['schemas']['NotificationView'];

export interface NotificationList {
  items: Notification[];
  /** How many are unread among those whose items still wait. */
  unread: number;
}

/** The served page with its count as a number: the description lets a number arrive as a string. */
export function asNotificationList(page: components['schemas']['NotificationPage'] | undefined): NotificationList {
  return { items: page?.items ?? [], unread: Number(page?.unread ?? 0) };
}

/** Unread and still waiting: what the bell counts. */
export function isUnread(notification: Notification): boolean {
  return (notification.readAt === null || notification.readAt === undefined) && notification.done !== true;
}

/** The kinds the inbox has words for (the server's `toolApproval`, `stepApproval` and `question`); any other reads as "Other". */
export function kindOf(notification: Notification): 'toolApproval' | 'stepApproval' | 'question' | 'other' {
  return notification.kind === 'toolApproval' || notification.kind === 'stepApproval' || notification.kind === 'question' ? notification.kind : 'other';
}

/** The key of the person's notifications in a workspace: under the inbox's area, so that what invalidates the inbox reads them again. */
export function notificationsKey(workspace: string): QueryKey {
  return key(workspace, 'inbox', 'notifications');
}

/** The person's notifications, newest first: the bell's count and the panel's list read the same answer. */
export function notificationsQuery(workspace: string) {
  return {
    queryKey: notificationsKey(workspace),
    queryFn: async ({ signal }: { signal: AbortSignal }) => asNotificationList(
      (await api.GET('/api/v1/workspaces/{workspace}/notifications', { signal, params: { path: { workspace }, query: { limit: 50 } } })).data),
  };
}
