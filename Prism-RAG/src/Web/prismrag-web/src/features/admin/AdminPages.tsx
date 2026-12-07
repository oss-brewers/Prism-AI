import {
  Badge,
  Button,
  Checkbox,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Dropdown,
  Field,
  Input,
  Link,
  MessageBar,
  MessageBarBody,
  Option,
  Text,
  Textarea,
} from '@fluentui/react-components';
import { useState, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';

import {
  auditExportUrl,
  useAdminUsers,
  useAdminWorkspaces,
  useAuditEvents,
  useCreateUser,
  useDeadLetterAction,
  useDeadLetters,
  useDeleteWorkspaceAsAdmin,
  usePlugins,
  useResetSetting,
  useResetUserPassword,
  useRuntimeSettings,
  useSandbox,
  useSandboxProviders,
  useSaveSandbox,
  useSetSetting,
  useTestSandbox,
  useUserAction,
  type AdminUser,
  type AdminWorkspace,
  type AuditEvent,
  type AuditFilter,
  type DeadLetter,
  type PluginEntry,
  type RuntimeSetting,
  type UserAction,
} from '@/api/admin';
import { fieldErrors } from '@/api/hooks';
import { ConfirmDialog, DataGrid, EmptyState, ErrorState, validation } from '@/components';
import { currentFormat } from '@/i18n/format';

import { AdminPage, useAdminStyles } from './AdminLayout';

function when(value: string | null | undefined, never: string): string {
  return value ? currentFormat().dateTime(value) : never;
}

/** The runtime settings catalogue (FR-ADM-003): each setting with its value, changed or reset in a dialog. */
export function AdminSettingsPage() {
  const { t } = useTranslation('admin');
  const settings = useRuntimeSettings();
  const [editing, setEditing] = useState<RuntimeSetting | undefined>();
  return (
    <AdminPage title={t('settings.title')}>
      <Text>{t('settings.intro')}</Text>
      {settings.error ? <ErrorState title={t('settings.error')} error={settings.error} /> : null}
      <DataGrid<RuntimeSetting>
        label={t('settings.title')}
        items={settings.data ?? []}
        rowKey={(setting) => setting.name}
        columns={[
          { key: 'name', header: t('settings.name'), render: (setting) => setting.name },
          {
            key: 'value',
            header: t('settings.value'),
            render: (setting) => shown(setting.value ?? setting.default, t('settings.configured')),
          },
          { key: 'description', header: t('settings.description'), render: (setting) => setting.description },
          {
            key: 'edit',
            header: t('users.actions'),
            render: (setting) => (
              <Button
                aria-label={`${t('settings.edit')} ${setting.name}`}
                onClick={() => {
                  setEditing(setting);
                }}
              >
                {t('settings.edit')}
              </Button>
            ),
          },
        ]}
      />
      {editing ? (
        <SettingDialog
          setting={editing}
          onClose={() => {
            setEditing(undefined);
          }}
        />
      ) : null}
    </AdminPage>
  );
}

// A JSON value as a person reads it: text without its quotes, the empty text as the configured value.
function shown(json: unknown, empty: string): string {
  if (typeof json !== 'string') {
    return JSON.stringify(json);
  }

  try {
    const value: unknown = JSON.parse(json);
    return value === '' ? empty : typeof value === 'string' ? value : json;
  } catch {
    return json;
  }
}

function initialText(setting: RuntimeSetting): string {
  const json = setting.value ?? setting.default;
  if (setting.type === 'json') {
    return json;
  }

  try {
    const value: unknown = JSON.parse(json);
    return typeof value === 'string' ? value : String(value);
  } catch {
    return json;
  }
}

/** Changes one setting: a choice, a number, a switch, text or JSON, as its type says. */
function SettingDialog({ setting, onClose }: { readonly setting: RuntimeSetting; readonly onClose: () => void }) {
  const { t } = useTranslation('admin');
  const styles = useAdminStyles();
  const set = useSetSetting();
  const reset = useResetSetting();
  const [text, setText] = useState(() => initialText(setting));
  const [local, setLocal] = useState<string | undefined>();
  const errors = fieldErrors(set.error);
  const choices = setting.choices ?? [];

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    let value: unknown = text;
    if (setting.type === 'integer') {
      value = Number(text);
    } else if (setting.type === 'boolean') {
      value = text === 'true';
    } else if (setting.type === 'json') {
      try {
        value = JSON.parse(text);
      } catch {
        setLocal(t('settings.notJson'));
        return;
      }
    }

    setLocal(undefined);
    set.mutate({ name: setting.name, value }, { onSuccess: onClose });
  };

  return (
    <Dialog
      open
      onOpenChange={(_, data) => {
        if (!data.open) onClose();
      }}
    >
      <DialogSurface>
        <form onSubmit={submit} noValidate>
          <DialogBody>
            <DialogTitle>{t('settings.editTitle', { name: setting.name })}</DialogTitle>
            <DialogContent className={styles.form}>
              <Text>{setting.description}</Text>
              {choices.length > 0 ? (
                <Field label={t('settings.value')} {...validation(errors.value)}>
                  <Dropdown
                    value={text === '' ? t('settings.configured') : text}
                    selectedOptions={[text]}
                    onOptionSelect={(_, data) => {
                      setText(data.optionValue ?? '');
                    }}
                  >
                    {choices.map((choice) => (
                      <Option key={choice} value={choice} text={choice === '' ? t('settings.configured') : choice}>
                        {choice === '' ? t('settings.configured') : choice}
                      </Option>
                    ))}
                  </Dropdown>
                </Field>
              ) : setting.type === 'boolean' ? (
                <Checkbox
                  label={t('settings.value')}
                  checked={text === 'true'}
                  onChange={(_, data) => {
                    setText(data.checked === true ? 'true' : 'false');
                  }}
                />
              ) : setting.type === 'json' ? (
                <Field label={t('settings.value')} hint={t('settings.jsonHint')} {...validation(local ?? errors.value)}>
                  <Textarea
                    value={text}
                    onChange={(_, data) => {
                      setText(data.value);
                    }}
                  />
                </Field>
              ) : (
                <Field label={t('settings.value')} {...validation(local ?? errors.value)}>
                  <Input
                    type={setting.type === 'integer' ? 'number' : 'text'}
                    value={text}
                    onChange={(_, data) => {
                      setText(data.value);
                    }}
                  />
                </Field>
              )}
              {set.error && !errors.value ? <ErrorState title={t('settings.error')} error={set.error} /> : null}
            </DialogContent>
            <DialogActions>
              <Button
                onClick={() => {
                  reset.mutate(setting.name, { onSuccess: onClose });
                }}
                disabled={reset.isPending}
              >
                {t('settings.reset')}
              </Button>
              <Button type="submit" appearance="primary" disabled={set.isPending}>
                {t('settings.save')}
              </Button>
            </DialogActions>
          </DialogBody>
        </form>
      </DialogSurface>
    </Dialog>
  );
}

const statusFilters = ['', 'active', 'deactivated', 'deleted'] as const;

/** Every account (FR-ADM-001): search, create, activate and deactivate, set a password, grant administration, delete. */
export function UsersPage() {
  const { t } = useTranslation('admin');
  const styles = useAdminStyles();
  const [search, setSearch] = useState('');
  const [status, setStatus] = useState('');
  const [cursor, setCursor] = useState<string | undefined>();
  const users = useAdminUsers(search, status, cursor);
  const act = useUserAction();
  const [confirming, setConfirming] = useState<{ user: AdminUser; action: UserAction } | undefined>();
  const [resetting, setResetting] = useState<AdminUser | undefined>();
  const [creating, setCreating] = useState(false);

  return (
    <AdminPage title={t('users.title')}>
      <div className={styles.row}>
        <Field label={t('users.search')}>
          <Input
            value={search}
            onChange={(_, data) => {
              setSearch(data.value);
              setCursor(undefined);
            }}
          />
        </Field>
        <Field label={t('users.status')}>
          <Dropdown
            value={t(`users.statuses.${status === '' ? 'all' : (status as 'active')}`)}
            selectedOptions={[status]}
            onOptionSelect={(_, data) => {
              setStatus(data.optionValue ?? '');
              setCursor(undefined);
            }}
          >
            {statusFilters.map((filter) => (
              <Option key={filter} value={filter}>
                {t(`users.statuses.${filter === '' ? 'all' : filter}`)}
              </Option>
            ))}
          </Dropdown>
        </Field>
        <Button
          appearance="primary"
          onClick={() => {
            setCreating(true);
          }}
        >
          {t('users.create')}
        </Button>
      </div>
      {users.error ? <ErrorState title={t('users.error')} error={users.error} /> : null}
      {act.error ? <ErrorState title={t('users.error')} error={act.error} /> : null}
      {users.data?.items.length === 0 ? <EmptyState title={t('users.none')} /> : null}
      {(users.data?.items.length ?? 0) > 0 ? (
        <DataGrid<AdminUser>
          label={t('users.title')}
          items={users.data?.items ?? []}
          rowKey={(user) => user.id}
          columns={[
            { key: 'email', header: t('users.email'), render: (user) => user.email },
            { key: 'name', header: t('users.name'), render: (user) => user.displayName },
            {
              key: 'status',
              header: t('users.status'),
              render: (user) => (
                <Badge
                  color={user.status === 'active' ? 'success' : user.status === 'deactivated' ? 'warning' : 'danger'}
                >
                  {t(`users.statuses.${user.status as 'active'}`)}
                </Badge>
              ),
            },
            {
              key: 'role',
              header: t('users.role'),
              render: (user) => (user.isPlatformAdmin ? t('users.administrator') : t('users.member')),
            },
            { key: 'last', header: t('users.lastSignIn'), render: (user) => when(user.lastSignInAt, t('users.never')) },
            {
              key: 'actions',
              header: t('users.actions'),
              render: (user) =>
                user.status === 'deleted' ? null : (
                  <div className={styles.actions}>
                    {(
                      [
                        user.status === 'active' ? 'deactivate' : 'activate',
                        user.isPlatformAdmin ? 'revoke' : 'grant',
                        'resetMfa',
                        'delete',
                      ] as const
                    ).map((action) => (
                      <Button
                        key={action}
                        size="small"
                        aria-label={`${t(`users.${action}`)} ${user.email}`}
                        onClick={() => {
                          setConfirming({ user, action });
                        }}
                      >
                        {t(`users.${action}`)}
                      </Button>
                    ))}
                    <Button
                      size="small"
                      aria-label={`${t('users.resetPassword')} ${user.email}`}
                      onClick={() => {
                        setResetting(user);
                      }}
                    >
                      {t('users.resetPassword')}
                    </Button>
                  </div>
                ),
            },
          ]}
        />
      ) : null}
      {users.data?.nextCursor ? (
        <Button
          onClick={() => {
            setCursor(users.data.nextCursor ?? undefined);
          }}
        >
          {t('more')}
        </Button>
      ) : null}
      <ConfirmDialog
        open={confirming !== undefined}
        title={confirming ? t(`users.${confirming.action}`) : ''}
        message={confirming ? t(`users.confirm.${confirming.action}`, { email: confirming.user.email }) : ''}
        confirmLabel={confirming ? t(`users.${confirming.action}`) : ''}
        busy={act.isPending}
        onCancel={() => {
          setConfirming(undefined);
        }}
        onConfirm={() => {
          if (confirming) {
            act.mutate(
              { user: confirming.user.id, action: confirming.action },
              {
                onSettled: () => {
                  setConfirming(undefined);
                },
              },
            );
          }
        }}
      />
      {resetting ? (
        <ResetPasswordDialog
          user={resetting}
          onClose={() => {
            setResetting(undefined);
          }}
        />
      ) : null}
      {creating ? (
        <CreateUserDialog
          onClose={() => {
            setCreating(false);
          }}
        />
      ) : null}
    </AdminPage>
  );
}

function CreateUserDialog({ onClose }: { readonly onClose: () => void }) {
  const { t } = useTranslation('admin');
  const styles = useAdminStyles();
  const create = useCreateUser();
  const [email, setEmail] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [password, setPassword] = useState('');
  const [isPlatformAdmin, setIsPlatformAdmin] = useState(false);
  const errors = fieldErrors(create.error);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    create.mutate({ email, displayName, password, isPlatformAdmin }, { onSuccess: onClose });
  };

  return (
    <Dialog
      open
      onOpenChange={(_, data) => {
        if (!data.open) onClose();
      }}
    >
      <DialogSurface>
        <form onSubmit={submit} noValidate>
          <DialogBody>
            <DialogTitle>{t('users.createTitle')}</DialogTitle>
            <DialogContent className={styles.form}>
              <Field label={t('users.email')} required {...validation(errors.email)}>
                <Input
                  type="email"
                  value={email}
                  onChange={(_, data) => {
                    setEmail(data.value);
                  }}
                />
              </Field>
              <Field label={t('users.name')} required {...validation(errors.displayName)}>
                <Input
                  value={displayName}
                  onChange={(_, data) => {
                    setDisplayName(data.value);
                  }}
                />
              </Field>
              <Field
                label={t('users.password')}
                hint={t('users.passwordHint')}
                required
                {...validation(errors.password)}
              >
                <Input
                  type="password"
                  value={password}
                  onChange={(_, data) => {
                    setPassword(data.value);
                  }}
                />
              </Field>
              <Checkbox
                label={t('users.makeAdmin')}
                checked={isPlatformAdmin}
                onChange={(_, data) => {
                  setIsPlatformAdmin(data.checked === true);
                }}
              />
              {create.error && Object.keys(errors).length === 0 ? (
                <ErrorState title={t('users.error')} error={create.error} />
              ) : null}
            </DialogContent>
            <DialogActions>
              <Button onClick={onClose}>{t('cancel', { ns: 'common' })}</Button>
              <Button type="submit" appearance="primary" disabled={create.isPending}>
                {t('users.create')}
              </Button>
            </DialogActions>
          </DialogBody>
        </form>
      </DialogSurface>
    </Dialog>
  );
}

function ResetPasswordDialog({ user, onClose }: { readonly user: AdminUser; readonly onClose: () => void }) {
  const { t } = useTranslation('admin');
  const styles = useAdminStyles();
  const reset = useResetUserPassword();
  const [password, setPassword] = useState('');
  const errors = fieldErrors(reset.error);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    reset.mutate({ user: user.id, newPassword: password });
  };

  return (
    <Dialog
      open
      onOpenChange={(_, data) => {
        if (!data.open) onClose();
      }}
    >
      <DialogSurface>
        <form onSubmit={submit} noValidate>
          <DialogBody>
            <DialogTitle>{t('users.resetTitle', { email: user.email })}</DialogTitle>
            <DialogContent className={styles.form}>
              <Field label={t('users.newPassword')} required {...validation(errors.newPassword)}>
                <Input
                  type="password"
                  value={password}
                  onChange={(_, data) => {
                    setPassword(data.value);
                  }}
                />
              </Field>
              {reset.isSuccess ? (
                <MessageBar intent="success">
                  <MessageBarBody>{t('users.resetDone')}</MessageBarBody>
                </MessageBar>
              ) : null}
              {reset.error && !errors.newPassword ? <ErrorState title={t('users.error')} error={reset.error} /> : null}
            </DialogContent>
            <DialogActions>
              <Button onClick={onClose}>{t('cancel', { ns: 'common' })}</Button>
              <Button type="submit" appearance="primary" disabled={reset.isPending || reset.isSuccess}>
                {t('users.save')}
              </Button>
            </DialogActions>
          </DialogBody>
        </form>
      </DialogSurface>
    </Dialog>
  );
}

/** Every workspace (FR-ADM-001): search, and delete one that is not personal. */
export function WorkspacesPage() {
  const { t } = useTranslation('admin');
  const styles = useAdminStyles();
  const [search, setSearch] = useState('');
  const [cursor, setCursor] = useState<string | undefined>();
  const workspaces = useAdminWorkspaces(search, cursor);
  const remove = useDeleteWorkspaceAsAdmin();
  const [deleting, setDeleting] = useState<AdminWorkspace | undefined>();

  return (
    <AdminPage title={t('workspaces.title')}>
      <div className={styles.row}>
        <Field label={t('workspaces.search')}>
          <Input
            value={search}
            onChange={(_, data) => {
              setSearch(data.value);
              setCursor(undefined);
            }}
          />
        </Field>
      </div>
      {workspaces.error ? <ErrorState title={t('workspaces.error')} error={workspaces.error} /> : null}
      {remove.error ? <ErrorState title={t('workspaces.error')} error={remove.error} /> : null}
      {workspaces.data?.items.length === 0 ? <EmptyState title={t('workspaces.none')} /> : null}
      {(workspaces.data?.items.length ?? 0) > 0 ? (
        <DataGrid<AdminWorkspace>
          label={t('workspaces.title')}
          items={workspaces.data?.items ?? []}
          rowKey={(workspace) => workspace.id}
          columns={[
            { key: 'name', header: t('workspaces.name'), render: (workspace) => workspace.name },
            { key: 'owner', header: t('workspaces.owner'), render: (workspace) => workspace.ownerEmail },
            { key: 'members', header: t('workspaces.members'), render: (workspace) => String(workspace.memberCount) },
            {
              key: 'kind',
              header: t('workspaces.kind'),
              render: (workspace) => (workspace.isPersonal ? t('workspaces.personal') : t('workspaces.shared')),
            },
            { key: 'created', header: t('workspaces.created'), render: (workspace) => when(workspace.createdAt, '') },
            {
              key: 'actions',
              header: t('users.actions'),
              render: (workspace) =>
                workspace.isPersonal ? null : (
                  <Button
                    size="small"
                    aria-label={`${t('workspaces.delete')} ${workspace.name}`}
                    onClick={() => {
                      setDeleting(workspace);
                    }}
                  >
                    {t('workspaces.delete')}
                  </Button>
                ),
            },
          ]}
        />
      ) : null}
      {workspaces.data?.nextCursor ? (
        <Button
          onClick={() => {
            setCursor(workspaces.data.nextCursor ?? undefined);
          }}
        >
          {t('more')}
        </Button>
      ) : null}
      <ConfirmDialog
        open={deleting !== undefined}
        title={t('workspaces.delete')}
        message={deleting ? t('workspaces.confirmDelete', { name: deleting.name }) : ''}
        confirmLabel={t('workspaces.delete')}
        busy={remove.isPending}
        onCancel={() => {
          setDeleting(undefined);
        }}
        onConfirm={() => {
          if (deleting) {
            remove.mutate(deleting.id, {
              onSettled: () => {
                setDeleting(undefined);
              },
            });
          }
        }}
      />
    </AdminPage>
  );
}

/** The plugin inventory (FR-ADM-005): version, kind, capabilities, providers, health and the state of the settings. */
export function PluginsPage() {
  const { t } = useTranslation('admin');
  const plugins = usePlugins();
  return (
    <AdminPage title={t('plugins.title')}>
      {plugins.error ? <ErrorState title={t('plugins.error')} error={plugins.error} /> : null}
      <DataGrid<PluginEntry>
        label={t('plugins.title')}
        items={plugins.data ?? []}
        rowKey={(plugin) => plugin.id}
        columns={[
          { key: 'id', header: t('plugins.id'), render: (plugin) => `${plugin.displayName} (${plugin.id})` },
          { key: 'version', header: t('plugins.version'), render: (plugin) => plugin.version },
          { key: 'kind', header: t('plugins.kind'), render: (plugin) => plugin.kind },
          { key: 'status', header: t('plugins.status'), render: (plugin) => plugin.status },
          { key: 'ports', header: t('plugins.ports'), render: (plugin) => plugin.implements.join(', ') },
          {
            key: 'providers',
            header: t('plugins.providers'),
            render: (plugin) =>
              plugin.providers
                .map((provider) =>
                  provider.selected
                    ? t('plugins.selected', { provider: `${provider.port}:${provider.key}` })
                    : `${provider.port}:${provider.key}`,
                )
                .join(', '),
          },
          {
            key: 'health',
            header: t('plugins.health'),
            render: (plugin) =>
              plugin.health
                ? `${t(`status.states.${plugin.health as 'healthy'}`)}${plugin.healthDescription ? `: ${plugin.healthDescription}` : ''}`
                : t('plugins.noHealth'),
          },
          {
            key: 'configuration',
            header: t('plugins.configuration'),
            render: (plugin) => (
              <>
                <Badge color={plugin.configuration === 'invalid' ? 'danger' : 'informative'}>
                  {t(`plugins.configurations.${plugin.configuration as 'valid'}`)}
                </Badge>
                {plugin.configurationErrors.map((error) => (
                  <Text key={error} block>
                    {error}
                  </Text>
                ))}
              </>
            ),
          },
        ]}
      />
    </AdminPage>
  );
}

/** The code sandbox (FR-ADM-004): the provider, its settings as JSON, and a test with a trivial script. */
export function SandboxPage() {
  const { t } = useTranslation('admin');
  const styles = useAdminStyles();
  const configuration = useSandbox();
  const providers = useSandboxProviders();
  const save = useSaveSandbox();
  const test = useTestSandbox();
  const [provider, setProvider] = useState<string | undefined>();
  const [settings, setSettings] = useState<string | undefined>();
  const [notJson, setNotJson] = useState(false);
  const chosen = provider ?? configuration.data?.provider ?? '';
  const text = settings ?? JSON.stringify(configuration.data?.settings ?? {}, null, 2);
  const labelOf = (key: string) =>
    key === ''
      ? t('sandbox.deployment')
      : key === 'none'
        ? t('sandbox.none')
        : (providers.data?.find((entry) => entry.key === key)?.displayName ?? key);

  const parsed = (): unknown => {
    try {
      setNotJson(false);
      return JSON.parse(text);
    } catch {
      setNotJson(true);
      return undefined;
    }
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const value = parsed();
    if (value !== undefined) {
      save.mutate({ provider: chosen, settings: value });
    }
  };

  return (
    <AdminPage title={t('sandbox.title')}>
      <Text>{t('sandbox.intro')}</Text>
      {configuration.error ? <ErrorState title={t('sandbox.error')} error={configuration.error} /> : null}
      {configuration.data ? <Text>{t('sandbox.source', { source: configuration.data.source })}</Text> : null}
      <form className={styles.form} onSubmit={submit} noValidate>
        <Field label={t('sandbox.provider')}>
          <Dropdown
            value={labelOf(chosen)}
            selectedOptions={[chosen]}
            onOptionSelect={(_, data) => {
              setProvider(data.optionValue ?? '');
            }}
          >
            {['', 'none', ...(providers.data ?? []).map((entry) => entry.key)].map((key) => (
              <Option key={key} value={key} text={labelOf(key)}>
                {labelOf(key)}
              </Option>
            ))}
          </Dropdown>
        </Field>
        <Field
          label={t('sandbox.settings')}
          {...validation(notJson ? t('settings.notJson') : fieldErrors(save.error).settings)}
        >
          <Textarea
            value={text}
            onChange={(_, data) => {
              setSettings(data.value);
            }}
          />
        </Field>
        <div className={styles.actions}>
          <Button type="submit" appearance="primary" disabled={save.isPending}>
            {t('sandbox.save')}
          </Button>
          <Button
            disabled={test.isPending}
            onClick={() => {
              const value = parsed();
              if (value !== undefined) {
                test.mutate({ provider: chosen === '' ? null : chosen, settings: value });
              }
            }}
          >
            {t('sandbox.test')}
          </Button>
        </div>
      </form>
      <div aria-live="polite">
        {save.isSuccess ? (
          <MessageBar intent="success">
            <MessageBarBody>{t('sandbox.saved')}</MessageBarBody>
          </MessageBar>
        ) : null}
        {save.error ? <ErrorState title={t('sandbox.error')} error={save.error} /> : null}
        {test.data ? (
          <MessageBar intent={test.data.succeeded ? 'success' : 'error'}>
            <MessageBarBody>
              {test.data.succeeded
                ? t('sandbox.succeeded', {
                    duration: Math.round(Number(test.data.durationMs)),
                    output: test.data.output,
                  })
                : t('sandbox.failed', { error: test.data.error ?? '' })}
            </MessageBarBody>
          </MessageBar>
        ) : null}
        {test.error ? <ErrorState title={t('sandbox.error')} error={test.error} /> : null}
      </div>
    </AdminPage>
  );
}

/**
 * The jobs the queue gave up on (NFR-AVAIL-009): their error and payload summary, re-driven once or discarded. A letter
 * whose payload is not a job envelope is shown as unreadable and can only be discarded.
 */
export function JobsPage() {
  const { t } = useTranslation('admin');
  const styles = useAdminStyles();
  const [queue, setQueue] = useState('');
  const letters = useDeadLetters(queue);
  const act = useDeadLetterAction();
  const [confirming, setConfirming] = useState<{ letter: DeadLetter; action: 'redrive' | 'discard' } | undefined>();

  return (
    <AdminPage title={t('jobs.title')}>
      <Text>{t('jobs.intro')}</Text>
      <div className={styles.row}>
        <Field label={t('jobs.queue')} hint={t('jobs.allQueues')}>
          <Input
            value={queue}
            onChange={(_, data) => {
              setQueue(data.value);
            }}
          />
        </Field>
      </div>
      {letters.error ? <ErrorState title={t('jobs.error')} error={letters.error} /> : null}
      {act.error ? <ErrorState title={t('jobs.error')} error={act.error} /> : null}
      {letters.data && !letters.data.supported ? <EmptyState title={t('jobs.unsupported')} /> : null}
      {letters.data?.supported && letters.data.items.length === 0 ? <EmptyState title={t('jobs.none')} /> : null}
      {(letters.data?.items.length ?? 0) > 0 ? (
        <DataGrid<DeadLetter>
          label={t('jobs.title')}
          items={letters.data?.items ?? []}
          rowKey={(letter) => letter.id}
          columns={[
            { key: 'job', header: t('jobs.job'), render: (letter) => `${letter.jobType} (${letter.jobId})` },
            { key: 'queue', header: t('jobs.queue'), render: (letter) => letter.queue },
            { key: 'attempts', header: t('jobs.attempts'), render: (letter) => String(letter.attempts) },
            {
              key: 'error',
              header: t('jobs.failure'),
              render: (letter) => <Text className={styles.code}>{letter.error}</Text>,
            },
            {
              key: 'payload',
              header: t('jobs.payload'),
              render: (letter) =>
                letter.payloadUnreadable ? (
                  <Text>{t('jobs.unreadable')}</Text>
                ) : (
                  <Text className={styles.code}>{letter.payloadSummary}</Text>
                ),
            },
            { key: 'dead', header: t('jobs.deadAt'), render: (letter) => when(letter.deadAt, '') },
            {
              key: 'actions',
              header: t('users.actions'),
              render: (letter) => (
                <div className={styles.actions}>
                  {/* A letter whose payload is not a job envelope can only be discarded: a re-drive would set it aside again. */}
                  {(letter.payloadUnreadable ? (['discard'] as const) : (['redrive', 'discard'] as const)).map(
                    (action) => (
                      <Button
                        key={action}
                        size="small"
                        aria-label={`${t(`jobs.${action}`)} ${letter.jobId}`}
                        onClick={() => {
                          setConfirming({ letter, action });
                        }}
                      >
                        {t(`jobs.${action}`)}
                      </Button>
                    ),
                  )}
                </div>
              ),
            },
          ]}
        />
      ) : null}
      <ConfirmDialog
        open={confirming !== undefined}
        title={confirming ? t(`jobs.${confirming.action}`) : ''}
        message={
          confirming
            ? t(confirming.action === 'redrive' ? 'jobs.confirmRedrive' : 'jobs.confirmDiscard', {
                job: confirming.letter.jobId,
              })
            : ''
        }
        confirmLabel={confirming ? t(`jobs.${confirming.action}`) : ''}
        busy={act.isPending}
        onCancel={() => {
          setConfirming(undefined);
        }}
        onConfirm={() => {
          if (confirming) {
            act.mutate(
              { id: confirming.letter.id, action: confirming.action },
              {
                onSettled: () => {
                  setConfirming(undefined);
                },
              },
            );
          }
        }}
      />
    </AdminPage>
  );
}

const noFilter: AuditFilter = { action: '', workspace: '', from: '', to: '' };

/** The audit log viewer (FR-ADM-008): filtered by action, workspace and time, and exported as JSON lines. */
export function AuditPage() {
  const { t } = useTranslation('admin');
  const styles = useAdminStyles();
  const [filter, setFilter] = useState<AuditFilter>(noFilter);
  const events = useAuditEvents(filter);
  const change = (key: keyof AuditFilter) => (_: unknown, data: { value: string }) => {
    setFilter((current) => ({ ...current, [key]: data.value }));
  };

  return (
    <AdminPage title={t('audit.title')}>
      <div className={styles.row}>
        <Field label={t('audit.action')}>
          <Input value={filter.action} onChange={change('action')} />
        </Field>
        <Field label={t('audit.workspace')}>
          <Input value={filter.workspace} onChange={change('workspace')} />
        </Field>
        <Field label={t('audit.from')}>
          <Input type="datetime-local" value={filter.from} onChange={change('from')} />
        </Field>
        <Field label={t('audit.to')}>
          <Input type="datetime-local" value={filter.to} onChange={change('to')} />
        </Field>
        <Link href={auditExportUrl(filter)} download="audit.jsonl">
          {t('audit.export')}
        </Link>
      </div>
      {events.error ? <ErrorState title={t('audit.error')} error={events.error} /> : null}
      {events.data?.length === 0 ? <EmptyState title={t('audit.none')} /> : null}
      {(events.data?.length ?? 0) > 0 ? (
        <DataGrid<AuditEvent>
          label={t('audit.title')}
          items={events.data ?? []}
          rowKey={(event) => String(event.sequence)}
          columns={[
            { key: 'at', header: t('audit.at'), render: (event) => when(event.at, '') },
            { key: 'action', header: t('audit.action'), render: (event) => event.action },
            { key: 'outcome', header: t('audit.outcome'), render: (event) => event.outcome },
            { key: 'actor', header: t('audit.actor'), render: (event) => event.actor },
            {
              key: 'target',
              header: t('audit.target'),
              render: (event) => (event.targetKind ? `${event.targetKind} ${event.targetId ?? ''}` : ''),
            },
            { key: 'workspace', header: t('audit.workspace'), render: (event) => event.workspace },
            { key: 'source', header: t('audit.source'), render: (event) => event.sourceAddress ?? '' },
          ]}
        />
      ) : null}
    </AdminPage>
  );
}
