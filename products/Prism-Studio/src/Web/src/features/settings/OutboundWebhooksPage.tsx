// The workspace's outbound webhooks (design 08, section 2.5; T9.4): addresses Studio calls when some of its events happen, each delivery
// signed with the webhook's secret. Administrators and owners (the Settings area's role) make, change, pause, rotate and delete them and read
// each one's deliveries; the signing secret is shown once, when it is made or rotated, and the one before a rotation still signs for the
// overlap.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AddRegular, ArrowSyncRegular, DeleteRegular, EditRegular, SendRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import type { components } from '@/api/schema.gen';
import { fieldProblems } from '@/forms/serverErrors';
import { formatDateTime, formatRelative } from '@/lib/format';
import { useRequiredWorkspace } from '@/lib/session';
import { ConfirmDialog, FormDialog, OneTimeSecretDialog } from '@/ui/Dialogs';
import { ActionMenu } from '@/ui/Menus';
import { Button, Caption1, Card, Checkbox, Field, Input, makeStyles, Select, Switch, Text, tokens } from '@/ui/primitives';
import { StatusBadge } from '@/ui/StatusBadge';
import { EmptyState, ErrorState, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

type Subscription = components['schemas']['WebhookSubscriptionView'];

/** The events an outbound webhook may take (the server's list), each with its words. */
const events = [
  ['studio.design.published', 'apps.outbound.event.published'],
  ['studio.run.failed', 'apps.outbound.event.runFailed'],
  ['studio.approval.waiting', 'apps.outbound.event.approvalWaiting'],
  ['studio.app.live_changed', 'apps.outbound.event.liveChanged'],
] as const;

const overlaps = [
  [0, 'apps.triggers.webhook.overlapOption.s0'],
  [3600, 'apps.triggers.webhook.overlapOption.s3600'],
  [86_400, 'apps.triggers.webhook.overlapOption.s86400'],
  [604_800, 'apps.triggers.webhook.overlapOption.s604800'],
] as const;

const useStyles = makeStyles({
  head: { display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: tokens.spacingHorizontalS, marginBlockEnd: tokens.spacingVerticalM },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalM },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  grow: { flexGrow: 1, minWidth: 0, overflowWrap: 'anywhere' },
  muted: { color: tokens.colorNeutralForeground3 },
  table: { width: '100%', borderCollapse: 'collapse', '& th, & td': { textAlign: 'start', padding: `${tokens.spacingVerticalXXS} ${tokens.spacingHorizontalS}`, borderBottom: `1px solid ${tokens.colorNeutralStroke2}` } },
});

const eventText = (type: string) => events.find(([e]) => e === type)?.[1];

function SubscriptionDialog({ subscription, onClose, onMade }: { subscription: Subscription | null; onClose: () => void; onMade: (secret: string) => void }) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const notify = useNotify();
  const ws = useRequiredWorkspace().slug;
  const [url, setUrl] = useState(subscription?.url ?? '');
  const [description, setDescription] = useState(subscription?.description ?? '');
  const [chosen, setChosen] = useState<string[]>(subscription?.events ?? []);
  const [enabled, setEnabled] = useState(subscription?.enabled ?? true);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const save = useMutation({
    mutationFn: async () => {
      const body = { url: url.trim(), description: description.trim(), events: chosen, enabled };
      return subscription
        ? (await api.PATCH('/api/v1/workspaces/{workspace}/webhook-subscriptions/{id}', { params: { path: { workspace: ws, id: subscription.id } }, body })).data!
        : (await api.POST('/api/v1/workspaces/{workspace}/webhook-subscriptions', { params: { path: { workspace: ws } }, body })).data!;
    },
    onSuccess: (saved) => {
      void client.invalidateQueries({ queryKey: key(ws, 'apps', 'outbound') });
      if (!subscription && saved.secret) onMade(saved.secret);
      else notify.success(t('apps.outbound.saved'));
    },
  });
  const invalid = (field: string) => (errors[field] ? { validationMessage: errors[field], validationState: 'error' as const } : {});
  return (
    <FormDialog open title={subscription ? t('apps.outbound.editTitle') : t('apps.outbound.new')} submitLabel={subscription ? t('apps.triggers.save') : t('apps.outbound.make')}
      submitDisabled={url.trim() === '' || chosen.length === 0} onClose={onClose}
      onSubmit={async () => {
        try {
          await save.mutateAsync();
          return true;
        } catch (e) {
          const found = Object.fromEntries(fieldProblems(e).filter((p) => ['url', 'events', 'description'].includes(p.field)).map((p) => [p.field, p.message]));
          if (Object.keys(found).length === 0) throw e;
          setErrors(found);
          return false;
        }
      }}>
      <Field label={t('apps.outbound.url')} hint={t('apps.outbound.urlHint')} required {...invalid('url')}>
        <Input type="url" value={url} onChange={(_, d) => { setUrl(d.value); setErrors({}); }} spellCheck={false} />
      </Field>
      <Field label={t('apps.outbound.description')} {...invalid('description')}>
        <Input value={description} onChange={(_, d) => setDescription(d.value)} />
      </Field>
      {/* A group of its own, not a Field: a Field would name each checkbox by its own label. */}
      <div role="group" aria-label={t('apps.outbound.events')} style={{ display: 'grid' }}>
        <Text weight="semibold">{t('apps.outbound.events')}</Text>
        {events.map(([e, text]) => (
          <Checkbox key={e} label={t(text)} checked={chosen.includes(e)} onChange={(_, d) => { setChosen(d.checked ? [...chosen, e] : chosen.filter((x) => x !== e)); setErrors({}); }} />
        ))}
        {errors.events && <Text role="alert">{errors.events}</Text>}
      </div>
      <Switch checked={enabled} onChange={(_, d) => setEnabled(d.checked)} label={t('apps.outbound.on')} />
    </FormDialog>
  );
}

function RotateDialog({ subscription, onClose, onRotated }: { subscription: Subscription; onClose: () => void; onRotated: (secret: string) => void }) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const ws = useRequiredWorkspace().slug;
  const [overlap, setOverlap] = useState('86400');
  return (
    <FormDialog open title={t('apps.outbound.rotateTitle')} submitLabel={t('apps.triggers.webhook.rotate')} onClose={onClose}
      onSubmit={async () => {
        const rotated = (await api.POST('/api/v1/workspaces/{workspace}/webhook-subscriptions/{id}:rotate', {
          params: { path: { workspace: ws, id: subscription.id } }, body: { overlapSeconds: Number(overlap) },
        })).data!;
        void client.invalidateQueries({ queryKey: key(ws, 'apps', 'outbound') });
        if (rotated.secret) onRotated(rotated.secret);
        return true;
      }}>
      <Text>{t('apps.outbound.rotateBody')}</Text>
      <Field label={t('apps.outbound.overlap')} hint={overlap === '0' ? t('apps.triggers.webhook.overlapNone') : t('apps.outbound.overlapHint')}>
        <Select value={overlap} onChange={(_, d) => setOverlap(d.value)}>
          {overlaps.map(([seconds, text]) => <option key={seconds} value={String(seconds)}>{t(text)}</option>)}
        </Select>
      </Field>
    </FormDialog>
  );
}

function Deliveries({ subscription }: { subscription: Subscription }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const ws = useRequiredWorkspace().slug;
  const deliveries = useQuery({
    queryKey: key(ws, 'apps', 'outbound', subscription.id, 'deliveries'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/webhook-subscriptions/{id}/deliveries', {
      signal, params: { path: { workspace: ws, id: subscription.id }, query: { limit: 20 } },
    })).data!.items ?? [],
  });
  if (deliveries.isPending) return <SkeletonRows rows={2} label={t('app.loading')} />;
  if (deliveries.error) return <ErrorState error={deliveries.error} onRetry={() => void deliveries.refetch()} compact />;
  if (deliveries.data.length === 0) return <Text className={styles.muted}>{t('apps.outbound.noDeliveries')}</Text>;
  return (
    <table className={styles.table} aria-label={t('apps.outbound.deliveriesOf', { url: subscription.url })}>
      <thead>
        <tr><th scope="col">{t('apps.outbound.when')}</th><th scope="col">{t('apps.outbound.event.title')}</th><th scope="col">{t('apps.outbound.state.title')}</th></tr>
      </thead>
      <tbody>
        {deliveries.data.map((d) => {
          const text = eventText(d.type);
          return (
            <tr key={d.id}>
              <td>{formatDateTime(d.createdAt)}</td>
              <td>{text ? t(text) : d.type}</td>
              <td>
                {d.state === 'delivered' ? t('apps.outbound.state.delivered', { when: d.deliveredAt ? formatRelative(d.deliveredAt) : '' })
                  : d.state === 'failed' ? t('apps.outbound.state.failed', { count: Number(d.attempts) })
                    : t('apps.outbound.state.pending', { count: Number(d.attempts), when: d.nextAttemptAt ? formatDateTime(d.nextAttemptAt) : '—' })}
              </td>
            </tr>
          );
        })}
      </tbody>
    </table>
  );
}

export default function OutboundWebhooksPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const list = useQuery({
    queryKey: key(ws, 'apps', 'outbound'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/webhook-subscriptions', { signal, params: { path: { workspace: ws } } })).data!.items ?? [],
  });
  const [editing, setEditing] = useState<Subscription | 'new' | null>(null);
  const [rotating, setRotating] = useState<Subscription | null>(null);
  const [deleting, setDeleting] = useState<Subscription | null>(null);
  const [open, setOpen] = useState<string | null>(null);
  const [secret, setSecret] = useState<{ title: string; value: string } | null>(null);
  const toggle = useMutation({
    mutationFn: async (s: Subscription) => (await api.PATCH('/api/v1/workspaces/{workspace}/webhook-subscriptions/{id}', { params: { path: { workspace: ws, id: s.id } }, body: { enabled: !s.enabled } })).data!,
    onSuccess: () => void client.invalidateQueries({ queryKey: key(ws, 'apps', 'outbound') }),
  });

  const items = list.data ?? [];
  return (
    <>
      <div className={styles.head}>
        <Text>{t('apps.outbound.intro')}</Text>
        {items.length > 0 && <Button icon={<AddRegular />} onClick={() => setEditing('new')}>{t('apps.outbound.new')}</Button>}
      </div>
      {list.isPending ? <SkeletonRows rows={3} label={t('app.loading')} />
        : list.error ? <ErrorState error={list.error} onRetry={() => void list.refetch()} />
          : items.length === 0 ? (
            <EmptyState icon={SendRegular} title={t('apps.outbound.none')} body={t('apps.outbound.noneBody')}
              action={<Button appearance="primary" icon={<AddRegular />} onClick={() => setEditing('new')}>{t('apps.outbound.new')}</Button>} />
          ) : (
            <ul className={styles.list} aria-label={t('apps.outbound.title')}>
              {items.map((s) => (
                <li key={s.id}>
                  <Card className={styles.card} role="group" aria-label={s.url}>
                    <div className={styles.row}>
                      <Text weight="semibold" className={styles.grow}>{s.url}</Text>
                      <StatusBadge status={s.enabled ? 'enabled' : 'disabled'} />
                      <ActionMenu label={t('apps.outbound.actions', { url: s.url })} actions={[
                        { id: 'edit', label: t('apps.triggers.edit'), icon: <EditRegular />, onSelect: () => setEditing(s) },
                        { id: 'toggle', label: s.enabled ? t('apps.outbound.pause') : t('apps.outbound.resume'), onSelect: () => toggle.mutate(s) },
                        { id: 'rotate', label: t('apps.triggers.webhook.rotate'), icon: <ArrowSyncRegular />, onSelect: () => setRotating(s) },
                        { id: 'delete', label: t('apps.triggers.delete'), icon: <DeleteRegular />, danger: true, onSelect: () => setDeleting(s) },
                      ]} />
                    </div>
                    {s.description && <Text>{s.description}</Text>}
                    <Caption1>{t('apps.outbound.takes', { events: s.events.map((e) => { const text = eventText(e); return text ? t(text) : e; }).join(', ') })}</Caption1>
                    {s.previousSecretExpiresAt && <Caption1 className={styles.muted}>{t('apps.outbound.previousUntil', { when: formatDateTime(s.previousSecretExpiresAt) })}</Caption1>}
                    <span>
                      <Button size="small" appearance="subtle" aria-expanded={open === s.id} onClick={() => setOpen(open === s.id ? null : s.id)}>
                        {open === s.id ? t('apps.outbound.hideDeliveries') : t('apps.outbound.showDeliveries')}
                      </Button>
                    </span>
                    {open === s.id && <Deliveries subscription={s} />}
                  </Card>
                </li>
              ))}
            </ul>
          )}
      {toggle.error && <ErrorState error={toggle.error} compact />}
      {editing !== null && (
        <SubscriptionDialog subscription={editing === 'new' ? null : editing} onClose={() => setEditing(null)}
          onMade={(value) => setSecret({ title: t('apps.outbound.newSecret'), value })} />
      )}
      {rotating && <RotateDialog subscription={rotating} onClose={() => setRotating(null)} onRotated={(value) => setSecret({ title: t('apps.outbound.rotatedSecret'), value })} />}
      <OneTimeSecretDialog open={secret !== null} title={secret?.title ?? ''} value={secret?.value ?? ''} onClose={() => setSecret(null)} />
      <ConfirmDialog open={deleting !== null} title={t('apps.outbound.deleteTitle', { url: deleting?.url ?? '' })} confirmLabel={t('apps.triggers.delete')} danger
        onClose={() => setDeleting(null)}
        onConfirm={async () => {
          if (!deleting) return;
          await api.DELETE('/api/v1/workspaces/{workspace}/webhook-subscriptions/{id}', { params: { path: { workspace: ws, id: deleting.id } } });
          void client.invalidateQueries({ queryKey: key(ws, 'apps', 'outbound') });
        }}>
        <Text>{t('apps.outbound.deleteBody')}</Text>
      </ConfirmDialog>
    </>
  );
}
