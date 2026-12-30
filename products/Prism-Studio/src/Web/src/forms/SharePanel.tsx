// Sharing (L08, sections 3.1 and 3.2; T4.3), wherever a resource that takes grants has a page: who holds a role on it by name (a member or a
// directory group), a person or a group added with a role, a role changed, a grant removed. A grant is beside the role a person holds in the
// workspace: Reader reads and uses, Editor also edits, tests and publishes, Owner also deletes, sets live and shares. A grant on a solution
// reaches its designs and apps. Only an administrator, the owner, or a holder of Owner on the resource reads and changes its grants: Studio
// refuses the others, and the panel then says who can, with no action.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { DeleteRegular, PeopleTeamRegular, PersonRegular, ShareRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { isApiError } from '@/api/problems';
import { asGrantRole, grantRoles, subjectValue, type Grant, type GrantRole, type GrantSubjectOption, type Shareable } from '@/api/sharing';
import { fieldProblems } from '@/forms/serverErrors';
import { formatDateTime, formatRelative } from '@/lib/format';
import { atLeast } from '@/lib/session';
import { WideDialog } from '@/ui/Dialogs';
import { Button, Caption1, Field, makeStyles, MessageBar, MessageBarActions, MessageBarBody, Select, Text, tokens } from '@/ui/primitives';
import { ErrorState, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({
  root: { display: 'grid', gap: tokens.spacingVerticalM },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  item: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, flexWrap: 'wrap' },
  who: { display: 'grid', minWidth: 0, flexGrow: 1 },
  name: { display: 'inline-flex', alignItems: 'center', gap: tokens.spacingHorizontalXS, overflowWrap: 'anywhere' },
  muted: { color: tokens.colorNeutralForeground3 },
  form: { display: 'flex', alignItems: 'start', gap: tokens.spacingHorizontalS, flexWrap: 'wrap', paddingBlockStart: tokens.spacingVerticalS, borderTop: `1px solid ${tokens.colorNeutralStroke2}` },
  grow: { flexGrow: 1, minWidth: '200px' },
  // The button sits on the fields' line, under their labels.
  submit: { marginBlockStart: '26px' },
});

const grantsKey = (workspace: string, resource: Shareable) => key(workspace, 'grants', resource.kind, resource.id);

function useGrants(workspace: string, resource: Shareable, enabled = true) {
  return useQuery({
    queryKey: grantsKey(workspace, resource),
    enabled,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/grants', {
      signal, params: { path: { workspace }, query: { resourceKind: resource.kind, resourceId: resource.id, limit: 200 } },
    })).data!.items,
  });
}

/**
 * Whether the person may share a resource: an administrator and the owner may share anything, known without asking; anyone else may when
 * they hold Owner on it by a grant, which Studio answers by letting them read its grants. Undefined while that is being read.
 */
export function useCanShare(workspace: string, role: string | undefined, resource: Shareable | undefined): boolean | undefined {
  const everywhere = atLeast(role, 'admin');
  const probe = useGrants(workspace, resource ?? { kind: 'solution', id: '', name: '' }, !everywhere && resource !== undefined && resource.id !== '');
  if (everywhere) return true;
  if (resource === undefined) return false;
  return probe.isSuccess ? true : probe.isError ? false : undefined;
}

/** The members and the directory groups a grant may be made to. A person who does not manage members reads no groups: people only. */
function useSubjects(workspace: string, enabled: boolean): { options: GrantSubjectOption[]; isPending: boolean } {
  const members = useQuery({
    queryKey: key(workspace, 'members', 'list'),
    enabled,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/members', { signal, params: { path: { workspace }, query: { limit: 200 } } })).data!,
  });
  const groups = useQuery({
    queryKey: key(workspace, 'groups', 'list'),
    enabled,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/groups', { signal, params: { path: { workspace } } })).data!,
  });
  return {
    isPending: members.isPending,
    options: [
      ...(members.data?.items ?? []).map((m): GrantSubjectOption => ({ kind: 'user', id: m.person.id, name: m.person.name, detail: m.person.email })),
      ...(groups.data?.items ?? []).map((g): GrantSubjectOption => ({ kind: 'group', id: g.id, name: g.name })),
    ],
  };
}

export function SharePanel({ workspace, resource }: { workspace: string; resource: Shareable }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const listKey = grantsKey(workspace, resource);
  const grants = useGrants(workspace, resource);
  // Who may be granted is read only once Studio has let the person read the grants.
  const subjects = useSubjects(workspace, grants.isSuccess);
  const [subject, setSubject] = useState('');
  const [role, setRole] = useState<GrantRole>('reader');
  const [subjectError, setSubjectError] = useState<string | undefined>(undefined);
  // The grant just removed, offered back in the panel itself: a toast would sit behind the dialog the panel may be in.
  const [removed, setRemoved] = useState<Grant | null>(null);

  const grant = useMutation({
    mutationFn: async (to: { kind: string; id: string; role: GrantRole }) => (await api.POST('/api/v1/workspaces/{workspace}/grants', {
      params: { path: { workspace } }, body: { resourceKind: resource.kind, resourceId: resource.id, subjectKind: to.kind, subjectId: to.id, role: to.role },
    })).data!,
    onSuccess: (made) => {
      client.setQueryData<Grant[]>(listKey, (list) => (list?.some((g) => g.id === made.id) ? list.map((g) => (g.id === made.id ? made : g)) : [...(list ?? []), made]));
      void client.invalidateQueries({ queryKey: listKey });
    },
  });
  const revoke = useMutation({
    mutationFn: async (g: Grant) => { await api.DELETE('/api/v1/workspaces/{workspace}/grants/{grant}', { params: { path: { workspace, grant: g.id } } }); return g; },
    onSuccess: (g) => {
      client.setQueryData<Grant[]>(listKey, (list) => list?.filter((x) => x.id !== g.id));
      setRemoved(g);
    },
  });
  // Removing a grant is undone by making it again; nothing is lost meanwhile but the access itself.
  const undo = (g: Grant) => grant.mutate({ kind: g.subject.kind, id: g.subject.id, role: asGrantRole(g.role) }, { onSuccess: () => setRemoved(null) });

  if (grants.isPending) return <SkeletonRows rows={2} label={t('app.loading')} />;
  if (isApiError(grants.error, 'studio.auth.forbidden')) return <Text className={styles.muted}>{t('sharing.notAllowed')}</Text>;
  if (grants.error) return <ErrorState error={grants.error} onRetry={() => void grants.refetch()} compact />;

  const items = grants.data;
  const held = new Set(items.map((g) => subjectValue(g.subject)));
  const free = subjects.options.filter((o) => !held.has(subjectValue(o)));
  const people = free.filter((o) => o.kind === 'user');
  const groups = free.filter((o) => o.kind === 'group');
  const chosen = free.find((o) => subjectValue(o) === subject);

  const add = async () => {
    if (!chosen) return;
    setSubjectError(undefined);
    setRemoved(null);
    try {
      await grant.mutateAsync({ kind: chosen.kind, id: chosen.id, role });
      notify.success(t('sharing.added', { name: chosen.name, role: t(`sharing.role.${role}`) }));
      setSubject('');
    } catch (e) {
      const placed = fieldProblems(e).find((p) => p.field === 'subjectId' || p.field === 'subjectKind');
      if (placed) setSubjectError(placed.message);
    }
  };

  return (
    <div className={styles.root}>
      <Text>{t(`sharing.intro.${resource.kind}`)}</Text>
      {items.length === 0 ? <Text className={styles.muted}>{t('sharing.none')}</Text> : (
        <ul className={styles.list} aria-label={t('sharing.list', { name: resource.name })}>
          {items.map((g) => (
            <li key={g.id} className={styles.item}>
              <span className={styles.who}>
                <Text weight="semibold" className={styles.name}>{g.subject.kind === 'group' ? <PeopleTeamRegular aria-hidden /> : <PersonRegular aria-hidden />}{g.subject.name}</Text>
                <Caption1 className={styles.muted}>
                  {g.subject.kind === 'group' ? t('sharing.group') : t('sharing.person')}{' · '}
                  <span title={formatDateTime(g.grantedAt)}>{t('sharing.since', { when: formatRelative(g.grantedAt) })}</span>
                </Caption1>
              </span>
              <Select aria-label={t('sharing.roleOf', { name: g.subject.name })} size="small" value={asGrantRole(g.role)} disabled={grant.isPending}
                onChange={(_, d) => grant.mutate({ kind: g.subject.kind, id: g.subject.id, role: asGrantRole(d.value) }, {
                  onSuccess: () => notify.success(t('sharing.changed', { name: g.subject.name, role: t(`sharing.role.${asGrantRole(d.value)}`) })),
                })}>
                {grantRoles.map((r) => <option key={r} value={r}>{t(`sharing.role.${r}`)}</option>)}
              </Select>
              <Button appearance="subtle" icon={<DeleteRegular />} aria-label={t('sharing.remove', { name: g.subject.name })} disabled={revoke.isPending} onClick={() => revoke.mutate(g)} />
            </li>
          ))}
        </ul>
      )}
      {removed && (
        <MessageBar intent="info" role="status">
          <MessageBarBody>{t('sharing.removed', { name: removed.subject.name, resource: resource.name })}</MessageBarBody>
          <MessageBarActions><Button size="small" disabled={grant.isPending} onClick={() => undo(removed)}>{t('common.undo')}</Button></MessageBarActions>
        </MessageBar>
      )}
      {revoke.error && <ErrorState error={revoke.error} compact />}
      <form className={styles.form} aria-label={t('sharing.addTitle')} onSubmit={(e) => { e.preventDefault(); void add(); }}>
        <Field className={styles.grow} label={t('sharing.subject')} hint={!subjects.isPending && free.length === 0 ? t('sharing.everyone') : t('sharing.subjectHint')}
          {...(subjectError ? { validationState: 'error' as const, validationMessage: subjectError } : {})}>
          <Select value={subject} onChange={(_, d) => { setSubject(d.value); setSubjectError(undefined); }}>
            <option value="">{t('sharing.choose')}</option>
            {people.length > 0 && (
              <optgroup label={t('sharing.people')}>
                {people.map((o) => <option key={subjectValue(o)} value={subjectValue(o)}>{o.detail ? t('sharing.personOption', { name: o.name, email: o.detail }) : o.name}</option>)}
              </optgroup>
            )}
            {groups.length > 0 && (
              <optgroup label={t('sharing.groups')}>
                {groups.map((o) => <option key={subjectValue(o)} value={subjectValue(o)}>{o.name}</option>)}
              </optgroup>
            )}
          </Select>
        </Field>
        <Field label={t('sharing.roleLabel')} hint={t(`sharing.roleHint.${role}`)}>
          <Select value={role} onChange={(_, d) => setRole(asGrantRole(d.value))}>
            {grantRoles.map((r) => <option key={r} value={r}>{t(`sharing.role.${r}`)}</option>)}
          </Select>
        </Field>
        <Button className={styles.submit} type="submit" appearance="primary" icon={<ShareRegular />} disabled={!chosen || grant.isPending}>{t('sharing.add')}</Button>
      </form>
      {grant.error && !subjectError && <ErrorState error={grant.error} compact />}
    </div>
  );
}

/** Sharing in a dialog, from a page's actions: what it changes is changed as it is chosen, so it only closes. */
export function ShareDialog({ workspace, resource, onClose }: { workspace: string; resource: Shareable | null; onClose: () => void }) {
  const { t } = useTranslation();
  return (
    <WideDialog open={resource !== null} size="medium" title={t('sharing.title', { name: resource?.name ?? '' })} onClose={onClose}>
      {resource !== null && <SharePanel workspace={workspace} resource={resource} />}
    </WideDialog>
  );
}
