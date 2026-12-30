// The person's notifications (T11.2), on their account: Studio always shows behind the bell what waits for them in a workspace; whether it
// also tells them by email is their own choice, kept for each workspace they are in, and on until they turn it off. An email names the item
// and links to the inbox; it never carries what the item holds.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { useLocation } from 'react-router';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { useSignedIn } from '@/lib/session';
import { makeStyles, Subtitle1, Switch, Text, tokens } from '@/ui/primitives';
import { ErrorState } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({
  section: { display: 'grid', gap: tokens.spacingVerticalM },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  item: {
    display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalM, padding: tokens.spacingHorizontalM, flexWrap: 'wrap',
    border: `1px solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusMedium,
  },
  grow: { flexGrow: 1, display: 'grid', minWidth: 0 },
  muted: { color: tokens.colorNeutralForeground3 },
});

const settingsKey = (workspace: string) => key(workspace, 'inbox', 'notification-settings');

function WorkspaceChoice({ slug, name }: { slug: string; name: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const settings = useQuery({
    queryKey: settingsKey(slug),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/notifications/settings', { signal, params: { path: { workspace: slug } } })).data!,
  });
  const save = useMutation({
    mutationFn: async (email: boolean) => (await api.PUT('/api/v1/workspaces/{workspace}/notifications/settings', { params: { path: { workspace: slug } }, body: { email } })).data!,
    // The switch moves at once and goes back, with the reason, if Studio refuses.
    onMutate: (email) => {
      const before = client.getQueryData<{ email: boolean }>(settingsKey(slug));
      client.setQueryData(settingsKey(slug), { email });
      return { before };
    },
    onSuccess: (saved) => {
      client.setQueryData(settingsKey(slug), saved);
      notify.success(t(saved.email ? 'account.notifications.on' : 'account.notifications.off', { name }));
    },
    onError: (error, _email, context) => {
      client.setQueryData(settingsKey(slug), context?.before);
      notify.error(error);
    },
  });
  return (
    <li className={styles.item}>
      <span className={styles.grow}>
        <Text weight="semibold">{name}</Text>
        {settings.error && <ErrorState error={settings.error} onRetry={() => void settings.refetch()} compact />}
      </span>
      <Switch checked={settings.data?.email === true} disabled={settings.data === undefined || save.isPending} label={t('account.notifications.email')}
        aria-label={t('account.notifications.emailFor', { name })} onChange={(_, d) => save.mutate(d.checked)} />
    </li>
  );
}

export function NotificationSettings() {
  const { t } = useTranslation();
  const styles = useStyles();
  const me = useSignedIn();
  const location = useLocation();
  const section = useRef<HTMLElement>(null);
  // The bell's panel links here: the section is brought into view.
  useEffect(() => {
    if (location.hash === '#notifications') section.current?.scrollIntoView?.({ block: 'start' });
  }, [location.hash]);
  return (
    <section ref={section} id="notifications" className={styles.section} aria-labelledby="notifications-heading">
      <Subtitle1 as="h2" id="notifications-heading">{t('account.notifications.title')}</Subtitle1>
      <Text>{t('account.notifications.intro')}</Text>
      {me.workspaces.length === 0 ? <Text className={styles.muted}>{t('account.notifications.none')}</Text> : (
        <ul className={styles.list} aria-label={t('account.notifications.workspaces')}>
          {me.workspaces.map((w) => <WorkspaceChoice key={w.slug} slug={w.slug} name={w.name} />)}
        </ul>
      )}
    </section>
  );
}
