// Members and groups (design 12, section 6.12; STU-WSP-9, STU-WSP-10): the workspace's members with their roles, invitations, and identity
// provider groups mapped to roles. A role change shows at once and rolls back with a message if Studio refuses it (design 12, section 5.8);
// removing a member is confirmed, naming what they lose; revoking an invitation or a mapping is done at once with Undo. Only the owner
// makes or unmakes an owner (L08, section 3.2): making one is confirmed, saying what an owner may do, and the last owner stays one.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { DeleteRegular, MailRegular, PeopleTeamRegular, PersonAddRegular, PersonStarRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { api } from '@/api/client';
import { areaKey, key } from '@/api/keys';
import type { Group, Invitation, Member, Page as ApiPage } from '@/api/pending';
import { SelectField, TextAreaField, TextField } from '@/forms/fields';
import { StudioFormView } from '@/forms/StudioFormView';
import { useStudioForm } from '@/forms/useStudioForm';
import { formatDate, formatRelative } from '@/lib/format';
import type { TextKey } from '@/i18n/i18n';
import { DataTable, type DataColumn } from '@/ui/DataTable';
import { ConfirmDialog } from '@/ui/Dialogs';
import { Badge, Button, Caption1, makeStyles, Select, Subtitle1, Text, tokens } from '@/ui/primitives';
import { EmptyState } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { atLeast, useRequiredWorkspace } from '@/lib/session';

export const assignableRoles = ['viewer', 'builder', 'admin'] as const;
const roleText: Record<string, TextKey> = { owner: 'role.owner', admin: 'role.admin', builder: 'role.builder', viewer: 'role.viewer' };

const useStyles = makeStyles({
  sections: { display: 'grid', gap: tokens.spacingVerticalXXL },
  section: { display: 'grid', gap: tokens.spacingVerticalM },
  head: { display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: tokens.spacingHorizontalM, flexWrap: 'wrap' },
  person: { display: 'grid', minWidth: 0 },
  muted: { color: tokens.colorNeutralForeground3 },
  form: { padding: tokens.spacingHorizontalL, borderRadius: tokens.borderRadiusLarge, border: `1px solid ${tokens.colorNeutralStroke2}` },
});

const emailPattern = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

function splitEmails(text: string): string[] {
  return text.split(/[\s,;]+/).map((e) => e.trim()).filter(Boolean);
}

function Members({ workspace, canManage, canTransfer }: { workspace: string; canManage: boolean; canTransfer: boolean }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const [removing, setRemoving] = useState<Member | null>(null);
  const [promoting, setPromoting] = useState<Member | null>(null);
  const listKey = key(workspace, 'members', 'list');
  const members = useQuery({
    queryKey: listKey,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/members', { signal, params: { path: { workspace }, query: { limit: 200 } } })).data!,
  });

  const changeRole = useMutation({
    mutationFn: async ({ member, role }: { member: Member; role: string }) =>
      (await api.PATCH('/api/v1/workspaces/{workspace}/members/{member}', { params: { path: { workspace, member: member.id } }, body: { role } })).data!,
    onMutate: async ({ member, role }) => {
      await client.cancelQueries({ queryKey: listKey });
      const before = client.getQueryData<ApiPage<Member>>(listKey);
      client.setQueryData<ApiPage<Member>>(listKey, (page) => page && { ...page, items: page.items.map((m) => (m.id === member.id ? { ...m, role } : m)) });
      return { before };
    },
    onError: (error, _vars, context) => {
      if (context?.before) client.setQueryData(listKey, context.before);
      notify.error(error);
    },
    onSettled: () => void client.invalidateQueries({ queryKey: listKey }),
  });

  const remove = async (member: Member) => {
    await api.DELETE('/api/v1/workspaces/{workspace}/members/{member}', { params: { path: { workspace, member: member.id } } });
    await client.invalidateQueries({ queryKey: listKey });
    notify.success(t('members.removed', { name: member.person.name }));
  };

  const makeOwner = async (member: Member) => {
    await api.PATCH('/api/v1/workspaces/{workspace}/members/{member}', { params: { path: { workspace, member: member.id } }, body: { role: 'owner' } });
    await client.invalidateQueries({ queryKey: listKey });
    notify.success(t('members.madeOwner', { name: member.person.name }));
  };
  const owners = (members.data?.items ?? []).filter((m) => m.role === 'owner').length;

  const columns: DataColumn<Member>[] = [
    {
      id: 'name', header: t('members.name'), sortValue: (m) => m.person.name,
      cell: (m) => (
        <span className={styles.person}>
          <Text weight="semibold">{m.person.name}</Text>
          <Caption1 className={styles.muted}>{m.person.email}</Caption1>
        </span>
      ),
    },
    {
      id: 'role', header: t('members.role'), sortValue: (m) => m.role, width: 180,
      cell: (m) => (m.role === 'owner' || !canManage ? <Text>{t(roleText[m.role] ?? 'role.viewer')}</Text> : (
        <Select aria-label={t('members.roleOf', { name: m.person.name })} value={m.role} size="small"
          onChange={(_, d) => changeRole.mutate({ member: m, role: d.value })}>
          {assignableRoles.map((r) => <option key={r} value={r}>{t(roleText[r]!)}</option>)}
        </Select>
      )),
    },
    { id: 'groups', header: t('members.groups'), cell: (m) => m.groups.join(', ') },
    { id: 'joined', header: t('members.joined'), sortValue: (m) => m.joinedAt, cell: (m) => <span title={formatDate(m.joinedAt)}>{formatRelative(m.joinedAt)}</span> },
  ];

  return (
    <section className={styles.section} aria-labelledby="members-heading">
      <Subtitle1 as="h2" id="members-heading">{t('members.title')}</Subtitle1>
      <DataTable label={t('members.title')} columns={columns} rows={members.data?.items} getRowId={(m) => m.id} persistKey="members"
        isLoading={members.isPending} error={members.error ?? undefined} onRetry={() => void members.refetch()} rowLabel={(m) => m.person.name}
        empty={<EmptyState icon={PeopleTeamRegular} title={t('members.empty')} body={t('members.emptyBody')} compact />}
        {...(canManage ? {
          rowActions: (m: Member) => [
            ...(canTransfer && m.role !== 'owner' ? [{ id: 'make-owner', label: t('members.makeOwner'), icon: <PersonStarRegular />, onSelect: () => setPromoting(m) }] : []),
            // An owner is unmade while another stays: the role shows at once, and goes back with the reason if Studio refuses.
            ...(canTransfer && m.role === 'owner' && owners > 1 ? [{ id: 'unmake-owner', label: t('members.unmakeOwner'), onSelect: () => changeRole.mutate({ member: m, role: 'admin' }) }] : []),
            {
              id: 'remove', label: t('members.remove'), icon: <DeleteRegular />, danger: true, onSelect: () => setRemoving(m),
              disabled: m.role === 'owner', ...(m.role === 'owner' ? { disabledReason: t('members.ownerStays') } : {}),
            },
          ],
        } : {})} />
      <ConfirmDialog open={promoting !== null} title={t('members.makeOwnerTitle', { name: promoting?.person.name ?? '' })} confirmLabel={t('members.makeOwnerConfirm')}
        onConfirm={() => (promoting ? makeOwner(promoting) : undefined)} onClose={() => setPromoting(null)}>
        <Text>{t('members.makeOwnerBody', { name: promoting?.person.name ?? '' })}</Text>
      </ConfirmDialog>
      <ConfirmDialog open={removing !== null} title={t('members.removeTitle', { name: removing?.person.name ?? '' })} confirmLabel={t('members.removeConfirm')} danger
        onConfirm={() => (removing ? remove(removing) : undefined)} onClose={() => setRemoving(null)}>
        <Text>{t('members.removeBody', { name: removing?.person.name ?? '' })}</Text>
      </ConfirmDialog>
    </section>
  );
}

function Invitations({ workspace }: { workspace: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const [inviting, setInviting] = useState(false);
  const listKey = key(workspace, 'members', 'invitations');
  const invitations = useQuery({
    queryKey: listKey,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/invitations', { signal, params: { path: { workspace } } })).data!,
  });
  const schema = z.object({
    emails: z.string().refine((v) => splitEmails(v).length > 0, t('members.emailsNeeded'))
      .refine((v) => splitEmails(v).every((e) => emailPattern.test(e)), t('members.emailsInvalid')),
    role: z.enum(assignableRoles),
  });
  const studio = useStudioForm(schema, {
    defaultValues: { emails: '', role: 'builder' },
    recoveryKey: 'invite',
    onSubmit: async (values, { idempotencyKey }) => {
      const emails = splitEmails(values.emails);
      await api.POST('/api/v1/workspaces/{workspace}/invitations', { params: { path: { workspace } }, body: { emails, role: values.role }, headers: { 'Idempotency-Key': idempotencyKey } });
      await client.invalidateQueries({ queryKey: listKey });
      notify.success(t('members.invited', { count: emails.length }));
      setInviting(false);
    },
  });

  const revoke = async (invitation: Invitation) => {
    await api.DELETE('/api/v1/workspaces/{workspace}/invitations/{invitation}', { params: { path: { workspace, invitation: invitation.id } } });
    await client.invalidateQueries({ queryKey: listKey });
    notify.undoable(t('members.revoked', { email: invitation.email }), () => {
      void api.POST('/api/v1/workspaces/{workspace}/invitations', { params: { path: { workspace } }, body: { emails: [invitation.email], role: invitation.role } })
        .then(() => client.invalidateQueries({ queryKey: listKey }), (error: unknown) => notify.error(error));
    });
  };

  const columns: DataColumn<Invitation>[] = [
    { id: 'email', header: t('members.email'), sortValue: (i) => i.email, cell: (i) => i.email },
    { id: 'role', header: t('members.role'), cell: (i) => t(roleText[i.role] ?? 'role.viewer') },
    { id: 'invitedBy', header: t('members.invitedBy'), cell: (i) => i.invitedBy.name },
    { id: 'expires', header: t('members.expires'), sortValue: (i) => i.expiresAt, cell: (i) => <span title={formatDate(i.expiresAt)}>{formatRelative(i.expiresAt)}</span> },
  ];

  return (
    <section className={styles.section} aria-labelledby="invitations-heading">
      <div className={styles.head}>
        <Subtitle1 as="h2" id="invitations-heading">{t('members.invitations')}</Subtitle1>
        {!inviting && <Button icon={<PersonAddRegular />} onClick={() => setInviting(true)}>{t('members.invite')}</Button>}
      </div>
      {inviting && (
        <div className={styles.form}>
          <StudioFormView studio={studio} submitLabel={t('members.sendInvitations')} label={t('members.invite')} onCancel={() => setInviting(false)}>
            <TextAreaField name="emails" label={t('members.emails')} help={t('members.emailsHelp')} rows={3} />
            <SelectField name="role" label={t('members.role')} options={assignableRoles.map((r) => ({ value: r, label: t(roleText[r]!) }))} />
          </StudioFormView>
        </div>
      )}
      <DataTable label={t('members.invitations')} columns={columns} rows={invitations.data?.items} getRowId={(i) => i.id}
        isLoading={invitations.isPending} error={invitations.error ?? undefined} onRetry={() => void invitations.refetch()} rowLabel={(i) => i.email}
        empty={<EmptyState icon={MailRegular} title={t('members.noInvitations')} compact />}
        rowActions={(i) => [{ id: 'revoke', label: t('members.revoke'), icon: <DeleteRegular />, onSelect: () => void revoke(i).catch((e: unknown) => notify.error(e)) }]} />
    </section>
  );
}

function Groups({ workspace }: { workspace: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const [mapping, setMapping] = useState(false);
  const listKey = key(workspace, 'groups', 'list');
  const groups = useQuery({
    queryKey: listKey,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/groups', { signal, params: { path: { workspace } } })).data!,
  });
  const setRole = useMutation({
    mutationFn: async ({ group, role }: { group: Group; role: string | null }) =>
      (await api.PATCH('/api/v1/workspaces/{workspace}/groups/{group}', { params: { path: { workspace, group: group.id } }, body: { role } })).data!,
    onMutate: async ({ group, role }) => {
      await client.cancelQueries({ queryKey: listKey });
      const before = client.getQueryData<ApiPage<Group>>(listKey);
      client.setQueryData<ApiPage<Group>>(listKey, (page) => page && {
        ...page, items: page.items.map((g) => (g.id === group.id ? { ...g, ...(role === null ? { role: undefined } : { role }) } as Group : g)),
      });
      return { before };
    },
    onError: (error, _vars, context) => {
      if (context?.before) client.setQueryData(listKey, context.before);
      notify.error(error);
    },
    onSettled: () => void client.invalidateQueries({ queryKey: areaKey(workspace, 'groups') }),
  });
  const schema = z.object({ name: z.string().trim().min(1, t('members.groupNeeded')), role: z.enum(assignableRoles) });
  const studio = useStudioForm(schema, {
    defaultValues: { name: '', role: 'viewer' },
    onSubmit: async (values, { idempotencyKey }) => {
      await api.POST('/api/v1/workspaces/{workspace}/groups', { params: { path: { workspace } }, body: { name: values.name.trim(), source: 'provider', role: values.role }, headers: { 'Idempotency-Key': idempotencyKey } });
      await client.invalidateQueries({ queryKey: listKey });
      setMapping(false);
    },
  });
  const unmap = async (group: Group) => {
    await api.DELETE('/api/v1/workspaces/{workspace}/groups/{group}', { params: { path: { workspace, group: group.id } } });
    await client.invalidateQueries({ queryKey: listKey });
    notify.undoable(t('members.unmapped', { name: group.name }), () => {
      void api.POST('/api/v1/workspaces/{workspace}/groups', { params: { path: { workspace } }, body: { name: group.name, source: group.source, ...(group.role ? { role: group.role } : {}) } })
        .then(() => client.invalidateQueries({ queryKey: listKey }), (error: unknown) => notify.error(error));
    });
  };
  const columns: DataColumn<Group>[] = [
    { id: 'name', header: t('members.group'), sortValue: (g) => g.name, cell: (g) => <Text weight="semibold">{g.name}</Text> },
    { id: 'source', header: t('members.source'), cell: (g) => <Badge appearance="outline" color="informative">{g.source === 'provider' ? t('members.fromProvider') : t('members.local')}</Badge> },
    {
      id: 'role', header: t('members.mappedRole'), width: 200,
      cell: (g) => (
        <Select aria-label={t('members.roleOfGroup', { name: g.name })} size="small" value={g.role ?? ''}
          onChange={(_, d) => setRole.mutate({ group: g, role: d.value === '' ? null : d.value })}>
          <option value="">{t('members.noRole')}</option>
          {assignableRoles.map((r) => <option key={r} value={r}>{t(roleText[r]!)}</option>)}
        </Select>
      ),
    },
    { id: 'members', header: t('members.memberCount'), align: 'end', sortValue: (g) => g.members?.length ?? 0, cell: (g) => g.members?.length ?? 0 },
  ];
  return (
    <section className={styles.section} aria-labelledby="groups-heading">
      <div className={styles.head}>
        <Subtitle1 as="h2" id="groups-heading">{t('members.groupsTitle')}</Subtitle1>
        {!mapping && <Button icon={<PeopleTeamRegular />} onClick={() => setMapping(true)}>{t('members.mapGroup')}</Button>}
      </div>
      <Text className={styles.muted}>{t('members.groupsIntro')}</Text>
      {mapping && (
        <div className={styles.form}>
          <StudioFormView studio={studio} submitLabel={t('members.mapSubmit')} label={t('members.mapGroup')} onCancel={() => setMapping(false)}>
            <TextField name="name" label={t('members.groupName')} help={t('members.groupNameHelp')} />
            <SelectField name="role" label={t('members.role')} options={assignableRoles.map((r) => ({ value: r, label: t(roleText[r]!) }))} />
          </StudioFormView>
        </div>
      )}
      <DataTable label={t('members.groupsTitle')} columns={columns} rows={groups.data?.items} getRowId={(g) => g.id}
        isLoading={groups.isPending} error={groups.error ?? undefined} onRetry={() => void groups.refetch()} rowLabel={(g) => g.name}
        empty={<EmptyState icon={PeopleTeamRegular} title={t('members.noGroups')} compact />}
        rowActions={(g) => [{ id: 'unmap', label: t('members.unmap'), icon: <DeleteRegular />, onSelect: () => void unmap(g).catch((e: unknown) => notify.error(e)) }]} />
    </section>
  );
}

export default function MembersPage() {
  const styles = useStyles();
  const workspace = useRequiredWorkspace();
  const slug = workspace.slug;
  const canManage = atLeast(workspace.role, 'admin');
  return (
    <div className={styles.sections}>
      <Members workspace={slug} canManage={canManage} canTransfer={atLeast(workspace.role, 'owner')} />
      {canManage && <Invitations workspace={slug} />}
      {canManage && <Groups workspace={slug} />}
    </div>
  );
}
