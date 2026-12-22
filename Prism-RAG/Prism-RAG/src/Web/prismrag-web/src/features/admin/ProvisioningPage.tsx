import { Badge, Button, Dropdown, Field, Input, Option, Text, Title3 } from '@fluentui/react-components';
import { useState, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';

import { useAdminWorkspaces } from '@/api/admin';
import { fieldErrors } from '@/api/hooks';
import {
  useCreateScimToken,
  useProvisionedGroups,
  useRevokeScimToken,
  useScimTokens,
  useSetGroupRoles,
  type CreatedScimToken,
  type GroupRole,
  type ProvisionedGroup,
  type ScimToken,
} from '@/api/mfa';
import { ConfirmDialog, CopyField, DataGrid, EmptyState, ErrorState, validation } from '@/components';
import { currentFormat } from '@/i18n/format';

import { AdminPage, useAdminStyles } from './AdminLayout';

const grantable = ['viewer', 'editor', 'admin'] as const;

function when(value: string | null | undefined, never: string): string {
  return value ? currentFormat().dateTime(value) : never;
}

/**
 * User provisioning over SCIM (FR-ID-007): the provisioning tokens an identity provider calls the SCIM endpoints with,
 * made, shown once and revoked here; and the groups the identity provider provisioned, each mapped to roles in
 * workspaces, which its members then hold.
 */
export function ProvisioningPage() {
  const { t } = useTranslation('admin');
  return (
    <AdminPage title={t('provisioning.title')}>
      <Text as="p">{t('provisioning.explain')}</Text>
      <TokenSection />
      <GroupSection />
    </AdminPage>
  );
}

function TokenSection() {
  const { t } = useTranslation('admin');
  const styles = useAdminStyles();
  const tokens = useScimTokens();
  const create = useCreateScimToken();
  const revoke = useRevokeScimToken();
  const [name, setName] = useState('');
  const [created, setCreated] = useState<CreatedScimToken | undefined>();
  const [revoking, setRevoking] = useState<ScimToken | undefined>();
  const errors = fieldErrors(create.error);

  return (
    <section className={styles.section} aria-labelledby="scim-tokens">
      <Title3 as="h2" id="scim-tokens">
        {t('provisioning.tokens')}
      </Title3>
      <form
        className={styles.row}
        noValidate
        onSubmit={(event: SubmitEvent) => {
          event.preventDefault();
          create.mutate(
            { name },
            {
              onSuccess: (token) => {
                setCreated(token);
                setName('');
              },
            },
          );
        }}
      >
        <Field label={t('provisioning.tokenName')} hint={t('provisioning.tokenNameHint')} {...validation(errors.name)}>
          <Input
            value={name}
            onChange={(_, data) => {
              setName(data.value);
            }}
          />
        </Field>
        <Button type="submit" appearance="primary" disabled={name.trim().length === 0 || create.isPending}>
          {t('provisioning.createToken')}
        </Button>
      </form>
      {created ? (
        <div className={styles.section} role="status">
          <Text weight="semibold">{t('provisioning.tokenOnce')}</Text>
          <CopyField label={t('provisioning.secret')} value={created.secret} />
          <CopyField label={t('provisioning.baseUrl')} value={created.scimBaseUrl} />
        </div>
      ) : null}
      {tokens.error ? <ErrorState title={t('provisioning.tokensError')} error={tokens.error} /> : null}
      {revoke.error ? <ErrorState title={t('provisioning.tokensError')} error={revoke.error} /> : null}
      {tokens.data?.length === 0 ? <EmptyState title={t('provisioning.noTokens')} /> : null}
      {(tokens.data?.length ?? 0) > 0 ? (
        <DataGrid<ScimToken>
          label={t('provisioning.tokens')}
          items={[...(tokens.data ?? [])]}
          rowKey={(token) => token.id}
          columns={[
            { key: 'name', header: t('provisioning.tokenName'), render: (token) => token.name },
            { key: 'prefix', header: t('provisioning.prefix'), render: (token) => token.prefix },
            { key: 'created', header: t('provisioning.createdAt'), render: (token) => when(token.createdAt, '') },
            {
              key: 'used',
              header: t('provisioning.lastUsed'),
              render: (token) => when(token.lastUsedAt, t('users.never')),
            },
            {
              key: 'state',
              header: t('users.status'),
              render: (token) =>
                token.revokedAt ? (
                  <Badge color="danger">{t('provisioning.revoked')}</Badge>
                ) : (
                  <Badge color="success">{t('provisioning.active')}</Badge>
                ),
            },
            {
              key: 'actions',
              header: t('users.actions'),
              render: (token) =>
                token.revokedAt ? null : (
                  <Button
                    size="small"
                    aria-label={t('provisioning.revokeOf', { name: token.name })}
                    onClick={() => {
                      setRevoking(token);
                    }}
                  >
                    {t('provisioning.revoke')}
                  </Button>
                ),
            },
          ]}
        />
      ) : null}
      <ConfirmDialog
        open={revoking !== undefined}
        title={t('provisioning.revoke')}
        message={t('provisioning.revokeMessage', { name: revoking?.name ?? '' })}
        confirmLabel={t('provisioning.revoke')}
        busy={revoke.isPending}
        onCancel={() => {
          setRevoking(undefined);
        }}
        onConfirm={() => {
          if (revoking) {
            revoke.mutate(revoking.id, {
              onSettled: () => {
                setRevoking(undefined);
              },
            });
          }
        }}
      />
    </section>
  );
}

function GroupSection() {
  const { t } = useTranslation('admin');
  const styles = useAdminStyles();
  const groups = useProvisionedGroups();

  return (
    <section className={styles.section} aria-labelledby="scim-groups">
      <Title3 as="h2" id="scim-groups">
        {t('provisioning.groups')}
      </Title3>
      <Text as="p">{t('provisioning.groupsExplain')}</Text>
      {groups.error ? <ErrorState title={t('provisioning.groupsError')} error={groups.error} /> : null}
      {groups.data?.length === 0 ? <EmptyState title={t('provisioning.noGroups')} /> : null}
      {(groups.data ?? []).map((group) => (
        <GroupRoles key={group.id} group={group} />
      ))}
    </section>
  );
}

/** One group, with the roles it grants, which the administrator changes and saves. */
function GroupRoles({ group }: { readonly group: ProvisionedGroup }) {
  const { t } = useTranslation('admin');
  const { t: common } = useTranslation('common');
  const styles = useAdminStyles();
  const set = useSetGroupRoles();
  const workspaces = useAdminWorkspaces('', undefined);
  const [roles, setRoles] = useState<GroupRole[]>(() =>
    group.roles.map((role) => ({ workspaceId: role.workspaceId, role: role.role })),
  );
  const [adding, setAdding] = useState<string | undefined>();
  const shared = (workspaces.data?.items ?? []).filter((workspace) => !workspace.isPersonal);
  const nameOf = (id: string) =>
    shared.find((workspace) => workspace.id === id)?.name ??
    group.roles.find((role) => role.workspaceId === id)?.workspaceName ??
    id;

  return (
    <form
      className={styles.section}
      aria-label={group.displayName}
      noValidate
      onSubmit={(event: SubmitEvent) => {
        event.preventDefault();
        set.mutate({ groupId: group.id, roles });
      }}
    >
      <Text weight="semibold">
        {t('provisioning.groupOf', { name: group.displayName, members: group.memberCount })}
      </Text>
      {set.error ? <ErrorState title={t('provisioning.groupsError')} error={set.error} /> : null}
      {set.isSuccess ? <Text role="status">{t('provisioning.saved')}</Text> : null}
      {roles.map((role) => (
        <div key={role.workspaceId} className={styles.row}>
          <Text>{nameOf(role.workspaceId)}</Text>
          <Dropdown
            aria-label={t('provisioning.roleIn', { name: nameOf(role.workspaceId) })}
            value={common(`roles.${role.role}`, { defaultValue: role.role })}
            selectedOptions={[role.role]}
            onOptionSelect={(_, data) => {
              setRoles((current) =>
                current.map((entry) =>
                  entry.workspaceId === role.workspaceId ? { ...entry, role: data.optionValue ?? entry.role } : entry,
                ),
              );
            }}
          >
            {grantable.map((name) => (
              <Option key={name} value={name}>
                {common(`roles.${name}`)}
              </Option>
            ))}
          </Dropdown>
          <Button
            size="small"
            aria-label={t('provisioning.unmapOf', { name: nameOf(role.workspaceId) })}
            onClick={() => {
              setRoles((current) => current.filter((entry) => entry.workspaceId !== role.workspaceId));
            }}
          >
            {t('provisioning.unmap')}
          </Button>
        </div>
      ))}
      <div className={styles.row}>
        <Field label={t('provisioning.addWorkspace')}>
          <Dropdown
            value={adding ? nameOf(adding) : ''}
            selectedOptions={adding ? [adding] : []}
            onOptionSelect={(_, data) => {
              setAdding(data.optionValue);
            }}
          >
            {shared
              .filter((workspace) => !roles.some((role) => role.workspaceId === workspace.id))
              .map((workspace) => (
                <Option key={workspace.id} value={workspace.id} text={workspace.name}>
                  {workspace.name}
                </Option>
              ))}
          </Dropdown>
        </Field>
        <Button
          disabled={adding === undefined}
          onClick={() => {
            if (adding) {
              setRoles((current) => [...current, { workspaceId: adding, role: 'viewer' }]);
              setAdding(undefined);
            }
          }}
        >
          {t('provisioning.map')}
        </Button>
        <Button type="submit" appearance="primary" disabled={set.isPending}>
          {t('provisioning.save')}
        </Button>
      </div>
    </form>
  );
}
