import {
  Button,
  Checkbox,
  Dropdown,
  Field,
  Input,
  Option,
  Spinner,
  Switch,
  Text,
  Title2,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useState, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import {
  fieldErrors,
  messageOf,
  useApiKeys,
  useChangeRole,
  useCreateApiKey,
  useDeleteAccount,
  useInvitations,
  useInvite,
  useMembers,
  useRemoveMember,
  useRevokeApiKey,
  useRevokeInvitation,
  useSession,
  useUpdateProfile,
  type ApiKey,
  type CreatedApiKey,
  type Invitation,
  type Member,
} from '@/api/hooks';
import { useSetWorkspaceMfaPolicy } from '@/api/mfa';
import { ConfirmDialog, CopyField, DataGrid, EmptyState, ErrorState, validation } from '@/components';
import { SchemaForm, type FormSchema } from '@/components/SchemaForm';
import { nativeNameOf, profileLocales } from '@/i18n/languages';

import { SecuritySection } from './SecuritySection';
import { useCurrentWorkspace } from './WorkspaceSwitcher';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  form: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM, maxWidth: '480px' },
  scopes: { display: 'flex', flexDirection: 'column', border: 'none', margin: 0, padding: 0 },
  error: { color: tokens.colorPaletteRedForeground1 },
});

const scopes = ['datasets:read', 'datasets:write', 'chat:use', 'agents:run', 'admin'] as const;

/** The signed-in user's name and preferences (FR-ID-041). */
export function ProfilePage() {
  const { t } = useTranslation('settings');
  const styles = useStyles();
  const session = useSession();
  const update = useUpdateProfile();
  if (!session.data) {
    return <Spinner label={t('loading')} />;
  }

  const schema: FormSchema = {
    properties: {
      displayName: { type: 'string', title: t('profile.displayName') },
      // Each language in its own name, so that a person who cannot read the current language finds theirs; a locale
      // the profile holds that is not offered stays a choice (FR-ADM-013).
      locale: {
        type: 'string',
        title: t('profile.locale'),
        description: t('profile.localeHint'),
        oneOf: [...new Set([...profileLocales, session.data.locale])].map((locale) => ({
          const: locale,
          title: nativeNameOf(locale),
        })),
      },
      timeZone: { type: 'string', title: t('profile.timeZone'), description: t('profile.timeZoneHint') },
      theme: {
        type: 'string',
        title: t('profile.theme'),
        oneOf: (['system', 'light', 'dark'] as const).map((theme) => ({
          const: theme,
          title: t(`profile.themes.${theme}`),
        })),
      },
    },
    required: ['displayName'],
  };

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('profile.title')}</Title2>
      {update.isSuccess ? <EmptyState title={t('profile.saved')} /> : null}
      <SchemaForm
        schema={schema}
        initial={{
          displayName: session.data.displayName,
          locale: session.data.locale,
          timeZone: session.data.timeZone,
          theme: session.data.theme,
        }}
        submitLabel={t('save')}
        busy={update.isPending}
        errors={fieldErrors(update.error)}
        onSubmit={(model) => {
          update.mutate(model);
        }}
      />
      <SecuritySection />
      <DeleteAccountSection email={session.data.email} />
    </main>
  );
}

/**
 * Deleting the account (FR-ID-042): the address typed again, and the password for an account that has one, then a
 * confirmation. Workspaces the user owns besides the personal one must be transferred or deleted first, which the
 * error then says.
 */
function DeleteAccountSection({ email }: { readonly email: string }) {
  const { t } = useTranslation('settings');
  const styles = useStyles();
  const navigate = useNavigate();
  const remove = useDeleteAccount();
  const [typed, setTyped] = useState('');
  const [password, setPassword] = useState('');
  const [confirming, setConfirming] = useState(false);
  const errors = fieldErrors(remove.error);

  return (
    <section aria-labelledby="delete-account">
      <Title2 as="h2" id="delete-account">
        {t('account.deleteTitle')}
      </Title2>
      <Text as="p">{t('account.deleteExplain')}</Text>
      <form
        className={styles.form}
        noValidate
        onSubmit={(event: SubmitEvent) => {
          event.preventDefault();
          setConfirming(true);
        }}
      >
        <Field label={t('account.confirmEmail', { email })} required {...validation(errors.email)}>
          <Input
            type="email"
            autoComplete="off"
            value={typed}
            onChange={(_, data) => {
              setTyped(data.value);
            }}
          />
        </Field>
        <Field label={t('account.password')} hint={t('account.passwordHint')}>
          <Input
            type="password"
            autoComplete="current-password"
            value={password}
            onChange={(_, data) => {
              setPassword(data.value);
            }}
          />
        </Field>
        {remove.error && Object.keys(errors).length === 0 ? (
          <Text className={styles.error} role="alert">
            {messageOf(remove.error)}
          </Text>
        ) : null}
        <Button type="submit" disabled={typed.length === 0 || remove.isPending}>
          {t('account.delete')}
        </Button>
      </form>
      <ConfirmDialog
        open={confirming}
        title={t('account.deleteTitle')}
        message={t('account.deleteMessage')}
        confirmLabel={t('account.delete')}
        busy={remove.isPending}
        onCancel={() => {
          setConfirming(false);
        }}
        onConfirm={() => {
          remove.mutate(
            { email: typed, password: password.length > 0 ? password : null },
            {
              onSuccess: () => void navigate('/sign-in'),
              onSettled: () => {
                setConfirming(false);
              },
            },
          );
        }}
      />
    </section>
  );
}

/** The members of the current workspace, their roles, and its invitations (FR-ID-011, 012). */
export function MembersPage() {
  const { t } = useTranslation('settings');
  const styles = useStyles();
  const { current } = useCurrentWorkspace();
  if (!current) {
    return <Spinner label={t('loading')} />;
  }

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('members.title', { name: current.name })}</Title2>
      {current.role === 'owner' && !current.isPersonal ? (
        <MfaPolicy workspace={current.id} required={current.requireMfa} />
      ) : null}
      <MemberList workspace={current.id} canManage={current.role === 'owner' || current.role === 'admin'} />
      {current.role === 'owner' || current.role === 'admin' ? <InvitationList workspace={current.id} /> : null}
    </main>
  );
}

/**
 * The owner's choice to require a second factor of the members (FR-ID-005): a member without one is blocked from the
 * workspace until they set one up. The owner needs one first, so that the setting does not shut them out.
 */
function MfaPolicy({ workspace, required }: { readonly workspace: string; readonly required: boolean }) {
  const { t } = useTranslation('settings');
  const set = useSetWorkspaceMfaPolicy(workspace);
  return (
    <section aria-labelledby="workspace-mfa">
      <Title2 as="h2" id="workspace-mfa">
        {t('members.mfa.title')}
      </Title2>
      <Switch
        label={t('members.mfa.require')}
        checked={required}
        disabled={set.isPending}
        onChange={(_, data) => {
          set.mutate(data.checked);
        }}
      />
      <Text as="p">{t('members.mfa.explain')}</Text>
      {set.error ? <ErrorState title={t('members.mfa.failed')} error={set.error} /> : null}
    </section>
  );
}

function MemberList({ workspace, canManage }: { readonly workspace: string; readonly canManage: boolean }) {
  const { t } = useTranslation('settings');
  const { t: common } = useTranslation('common');
  const members = useMembers(workspace);
  const changeRole = useChangeRole(workspace);
  const remove = useRemoveMember(workspace);
  const [removing, setRemoving] = useState<Member | undefined>();
  if (members.error) {
    return <ErrorState title={t('members.error')} error={members.error} />;
  }

  return (
    <>
      <DataGrid<Member>
        label={t('members.title', { name: '' })}
        items={members.data ?? []}
        rowKey={(member) => member.userId}
        columns={[
          { key: 'name', header: t('members.name'), render: (member) => member.displayName },
          { key: 'email', header: t('members.email'), render: (member) => member.email },
          {
            key: 'role',
            header: t('members.role'),
            render: (member) =>
              canManage && member.role !== 'owner' ? (
                <Dropdown
                  aria-label={t('members.roleOf', { name: member.displayName })}
                  value={common(`roles.${member.role}`, { defaultValue: member.role })}
                  selectedOptions={[member.role]}
                  onOptionSelect={(_, data) => {
                    changeRole.mutate({ userId: member.userId, role: data.optionValue ?? member.role });
                  }}
                >
                  {(['admin', 'editor', 'viewer'] as const).map((role) => (
                    <Option key={role} value={role}>
                      {common(`roles.${role}`)}
                    </Option>
                  ))}
                </Dropdown>
              ) : (
                common(`roles.${member.role}`, { defaultValue: member.role })
              ),
          },
          {
            key: 'actions',
            header: t('actions'),
            render: (member) =>
              canManage && member.role !== 'owner' ? (
                <Button
                  onClick={() => {
                    setRemoving(member);
                  }}
                >
                  {t('members.remove')}
                </Button>
              ) : null,
          },
        ]}
      />
      <ConfirmDialog
        open={removing !== undefined}
        title={t('members.removeTitle')}
        message={t('members.removeMessage', { name: removing?.displayName ?? '' })}
        confirmLabel={t('members.remove')}
        busy={remove.isPending}
        onCancel={() => {
          setRemoving(undefined);
        }}
        onConfirm={() => {
          if (removing) {
            remove.mutate(removing.userId, {
              onSettled: () => {
                setRemoving(undefined);
              },
            });
          }
        }}
      />
    </>
  );
}

function InvitationList({ workspace }: { readonly workspace: string }) {
  const { t } = useTranslation('settings');
  const { t: common } = useTranslation('common');
  const styles = useStyles();
  const invitations = useInvitations(workspace);
  const invite = useInvite(workspace);
  const revoke = useRevokeInvitation(workspace);
  const [email, setEmail] = useState('');
  const [role, setRole] = useState('editor');
  const errors = fieldErrors(invite.error);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    invite.mutate(
      { email, role },
      {
        onSuccess: () => {
          setEmail('');
        },
      },
    );
  };

  return (
    <section aria-labelledby="invitations">
      <Title2 as="h2" id="invitations">
        {t('invitations.title')}
      </Title2>
      <form className={styles.form} onSubmit={submit} noValidate>
        <Field
          label={t('invitations.email')}
          required
          {...validation(
            errors.email ?? (invite.error && Object.keys(errors).length === 0 ? messageOf(invite.error) : undefined),
          )}
        >
          <Input
            type="email"
            value={email}
            onChange={(_, data) => {
              setEmail(data.value);
            }}
          />
        </Field>
        <Field label={t('invitations.role')}>
          <Dropdown
            value={common(`roles.${role}`, { defaultValue: role })}
            selectedOptions={[role]}
            onOptionSelect={(_, data) => {
              setRole(data.optionValue ?? 'editor');
            }}
          >
            {(['admin', 'editor', 'viewer'] as const).map((choice) => (
              <Option key={choice} value={choice}>
                {common(`roles.${choice}`)}
              </Option>
            ))}
          </Dropdown>
        </Field>
        <Button type="submit" appearance="primary" disabled={invite.isPending}>
          {t('invitations.send')}
        </Button>
      </form>
      {invite.data?.link ? <CopyField label={t('invitations.link')} value={invite.data.link} /> : null}
      {(invitations.data ?? []).length === 0 ? (
        <EmptyState title={t('invitations.none')}>{t('invitations.noneNext')}</EmptyState>
      ) : (
        <DataGrid<Invitation>
          label={t('invitations.title')}
          items={invitations.data ?? []}
          rowKey={(invitation) => invitation.id}
          columns={[
            { key: 'email', header: t('invitations.email'), render: (invitation) => invitation.email },
            {
              key: 'role',
              header: t('invitations.role'),
              render: (invitation) => common(`roles.${invitation.role}`, { defaultValue: invitation.role }),
            },
            { key: 'status', header: t('invitations.status'), render: (invitation) => invitation.status },
            {
              key: 'actions',
              header: t('actions'),
              render: (invitation) =>
                invitation.status === 'pending' ? (
                  <Button
                    onClick={() => {
                      revoke.mutate(invitation.id);
                    }}
                  >
                    {t('invitations.revoke')}
                  </Button>
                ) : null,
            },
          ]}
        />
      )}
    </section>
  );
}

/** The user's API keys in the current workspace (FR-ID-030): the secret shown once, a confirmation before revoking. */
export function ApiKeysPage() {
  const { t } = useTranslation('settings');
  const styles = useStyles();
  const keys = useApiKeys();
  const create = useCreateApiKey();
  const revoke = useRevokeApiKey();
  const [name, setName] = useState('');
  const [chosen, setChosen] = useState<readonly string[]>(['datasets:read']);
  const [created, setCreated] = useState<CreatedApiKey | undefined>();
  const [revoking, setRevoking] = useState<ApiKey | undefined>();
  const errors = fieldErrors(create.error);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    create.mutate(
      { name, scopes: [...chosen] },
      {
        onSuccess: (key) => {
          setCreated(key);
          setName('');
        },
      },
    );
  };

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('keys.title')}</Title2>
      <form className={styles.form} onSubmit={submit} noValidate>
        <Field label={t('keys.name')} required {...validation(errors.name)}>
          <Input
            value={name}
            onChange={(_, data) => {
              setName(data.value);
            }}
          />
        </Field>
        {/* A fieldset, not a Field: a Field gives every control in it the field's own label. */}
        <fieldset className={styles.scopes} aria-describedby={errors.scopes ? 'key-scopes-error' : undefined}>
          <legend>{t('keys.scopes')}</legend>
          {scopes.map((scope) => (
            <Checkbox
              key={scope}
              label={<span translate="no">{scope}</span>}
              checked={chosen.includes(scope)}
              onChange={(_, data) => {
                setChosen((current) =>
                  data.checked === true ? [...current, scope] : current.filter((held) => held !== scope),
                );
              }}
            />
          ))}
          {errors.scopes ? (
            <Text id="key-scopes-error" className={styles.error}>
              {errors.scopes}
            </Text>
          ) : null}
        </fieldset>
        <Button type="submit" appearance="primary" disabled={create.isPending}>
          {t('keys.create')}
        </Button>
      </form>
      {created ? (
        <section aria-live="polite">
          <CopyField label={t('keys.secret')} value={created.secret} />
          <Button
            onClick={() => {
              setCreated(undefined);
            }}
          >
            {t('keys.secretDone')}
          </Button>
        </section>
      ) : null}
      {keys.error ? <ErrorState title={t('keys.error')} error={keys.error} /> : null}
      {keys.data?.length === 0 ? (
        <EmptyState title={t('keys.none')}>{t('keys.noneNext')}</EmptyState>
      ) : (
        <DataGrid<ApiKey>
          label={t('keys.title')}
          items={keys.data ?? []}
          rowKey={(key) => key.id}
          columns={[
            { key: 'name', header: t('keys.name'), render: (key) => key.name },
            { key: 'prefix', header: t('keys.prefix'), render: (key) => key.prefix },
            { key: 'scopes', header: t('keys.scopes'), render: (key) => key.scopes.join(', ') },
            {
              key: 'status',
              header: t('keys.status'),
              render: (key) => (key.revokedAt ? t('keys.revoked') : t('keys.active')),
            },
            {
              key: 'actions',
              header: t('actions'),
              render: (key) =>
                key.revokedAt ? null : (
                  <Button
                    onClick={() => {
                      setRevoking(key);
                    }}
                  >
                    {t('keys.revoke')}
                  </Button>
                ),
            },
          ]}
        />
      )}
      <ConfirmDialog
        open={revoking !== undefined}
        title={t('keys.revokeTitle')}
        message={t('keys.revokeMessage', { name: revoking?.name ?? '' })}
        confirmLabel={t('keys.revoke')}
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
    </main>
  );
}
