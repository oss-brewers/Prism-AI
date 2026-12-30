// Account (design 12, section 6.14; L08, section 1.1): name, language, theme and density; the password, changed with the current one; second
// factors (an authenticator app, with its recovery codes shown once, and made again on request) and passkeys; whether Studio emails the person
// about what waits for them, by workspace (NotificationSettings); active sessions, each signed out on its own or all with "Sign out everywhere".
import { useMutation, useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query';
import { DeleteRegular, KeyMultipleRegular, PasswordRegular, PersonPasskeyRegular, PhoneKeyRegular, SignOutRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { api } from '@/api/client';
import { key, outsideWorkspace } from '@/api/keys';
import type { Me, Passkey, PasskeyOptions, UserSession } from '@/api/pending';
import { isApiError } from '@/api/problems';
import { fieldProblems } from '@/forms/serverErrors';
import { formatDate, formatRelative } from '@/lib/format';
import { usePreferences, type Density, type ThemeChoice } from '@/lib/preferences';
import { secondFactorRequired, useSignedIn } from '@/lib/session';
import { createAttestation, passkeysSupported, wasDismissed } from '@/lib/webauthn';
import { DataTable, type DataColumn } from '@/ui/DataTable';
import { ConfirmDialog, FormDialog, OneTimeSecretDialog } from '@/ui/Dialogs';
import { InlineEdit } from '@/ui/InlineEdit';
import { Page } from '@/ui/Page';
import { Badge, Button, Field, Input, Link, makeStyles, Radio, RadioGroup, Select, Subtitle1, Text, tokens } from '@/ui/primitives';
import { EmptyState, Loadable } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { NotificationSettings } from './NotificationSettings';

const useStyles = makeStyles({
  sections: { display: 'grid', gap: tokens.spacingVerticalXXXL, maxWidth: '880px' },
  section: { display: 'grid', gap: tokens.spacingVerticalM },
  head: { display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: tokens.spacingHorizontalM, flexWrap: 'wrap' },
  fields: { display: 'grid', gap: tokens.spacingVerticalL, gridTemplateColumns: 'repeat(auto-fit, minmax(240px, 1fr))' },
  factor: {
    display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalM, padding: tokens.spacingHorizontalM, flexWrap: 'wrap',
    border: `1px solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusMedium,
  },
  grow: { flexGrow: 1, display: 'grid' },
  muted: { color: tokens.colorNeutralForeground3 },
  secret: { fontFamily: tokens.fontFamilyMonospace, overflowWrap: 'anywhere' },
});

const meKey = key(outsideWorkspace, 'me');
const mfaKey = key(outsideWorkspace, 'me', 'mfa');

/** A second factor set up here marks this session: what a workspace refused for the lack of one is read anew, so that the workspace opens. */
function admitAgain(client: QueryClient): void {
  void client.resetQueries({ predicate: (q) => isApiError(q.state.error, secondFactorRequired) });
}

/** The fewest characters a password may have: the host's default, which it checks again. */
const minimumPasswordLength = 12;

/** Recovery codes as a file: one to a line. */
function recoveryFile(codes: string | null): { fileName: string; text: string } {
  return { fileName: 'prism-studio-recovery-codes.txt', text: `${(codes ?? '').split(/\s+/).filter(Boolean).join('\n')}\n` };
}

function Profile() {
  const { t } = useTranslation();
  const styles = useStyles();
  const me = useSignedIn();
  const client = useQueryClient();
  const theme = usePreferences((s) => s.theme);
  const setTheme = usePreferences((s) => s.setTheme);
  const density = usePreferences((s) => s.density);
  const setDensity = usePreferences((s) => s.setDensity);
  const save = async (changes: { name?: string; locale?: string }) => {
    const before = client.getQueryData<Me>(meKey);
    client.setQueryData<Me>(meKey, (m) => m && { ...m, ...changes });
    try {
      client.setQueryData(meKey, (await api.PATCH('/api/v1/me', { body: changes })).data);
    } catch (error) {
      client.setQueryData(meKey, before);
      throw error;
    }
  };
  return (
    <section className={styles.section} aria-labelledby="profile-heading">
      <Subtitle1 as="h2" id="profile-heading">{t('account.profile')}</Subtitle1>
      <div className={styles.fields}>
        <Field label={t('account.name')}>
          <InlineEdit value={me.name} label={t('account.name')} onSave={(name) => save({ name })} validate={(v) => (v === '' ? t('account.nameNeeded') : undefined)} />
        </Field>
        <Field label={t('account.email')}>
          <Text>{me.email}</Text>
        </Field>
        <Field label={t('account.language')} hint={t('account.languageHint')}>
          <Select value={me.locale ?? 'en-GB'} onChange={(_, d) => void save({ locale: d.value })}>
            <option value="en-GB">{t('account.englishUk')}</option>
          </Select>
        </Field>
      </div>
      <div className={styles.fields}>
        <Field label={t('theme.label')}>
          <RadioGroup value={theme} onChange={(_, d) => setTheme(d.value as ThemeChoice)}>
            <Radio value="system" label={t('account.themeSystem')} />
            <Radio value="light" label={t('account.themeLight')} />
            <Radio value="dark" label={t('account.themeDark')} />
            <Radio value="high-contrast" label={t('account.themeHighContrast')} />
          </RadioGroup>
        </Field>
        <Field label={t('density.label')}>
          <RadioGroup value={density} onChange={(_, d) => setDensity(d.value as Density)}>
            <Radio value="comfortable" label={t('account.densityComfortable')} />
            <Radio value="compact" label={t('account.densityCompact')} />
          </RadioGroup>
        </Field>
      </div>
    </section>
  );
}

function Authenticator() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const mfa = useQuery({ queryKey: mfaKey, queryFn: async ({ signal }) => (await api.GET('/api/v1/me/mfa', { signal })).data! });
  const [enrolment, setEnrolment] = useState<{ secret: string; uri: string } | null>(null);
  const [code, setCode] = useState('');
  const [codeError, setCodeError] = useState<string | null>(null);
  const [codes, setCodes] = useState<string | null>(null);
  const [removing, setRemoving] = useState(false);
  const on = mfa.data?.methods.includes('totp') === true;
  const start = useMutation({
    mutationFn: async () => (await api.POST('/api/v1/me/mfa/totp')).data!,
    onSuccess: (data) => { setCode(''); setCodeError(null); setEnrolment(data); },
    onError: (e) => notify.error(e),
  });
  const confirm = async (): Promise<boolean> => {
    try {
      const result = (await api.POST('/api/v1/me/mfa/totp:confirm', { body: { code: code.trim() } })).data!;
      setEnrolment(null);
      // The codes' dialog opens once this one has closed: a dialog made while another is open stays hidden from screen readers.
      const shown = (result.recoveryCodes ?? []).join('  ');
      setTimeout(() => setCodes(shown), 0);
      await client.invalidateQueries({ queryKey: key(outsideWorkspace, 'me') });
      admitAgain(client);
      return true;
    } catch (error) {
      const onField = fieldProblems(error).find((p) => p.field === 'code');
      if (onField) {
        setCodeError(onField.message);
        return false;
      }
      throw error;
    }
  };
  return (
    <div className={styles.factor}>
      <PhoneKeyRegular fontSize={24} aria-hidden />
      <span className={styles.grow}>
        <Text weight="semibold">{t('account.authenticator')}</Text>
        <Text size={200} className={styles.muted}>{t('account.authenticatorHint')}</Text>
      </span>
      <Loadable query={mfa} loadingLabel={t('app.loading')} lines={1}>
        {() => (on ? (
          <>
            <Badge color="success" appearance="tint">{t('account.on')}</Badge>
            <Button onClick={() => setRemoving(true)}>{t('account.turnOff')}</Button>
          </>
        ) : <Button onClick={() => start.mutate()} disabled={start.isPending}>{t('account.setUp')}</Button>)}
      </Loadable>
      <FormDialog open={enrolment !== null} title={t('account.setUpTitle')} submitLabel={t('account.turnOn')} submitDisabled={code.trim().length < 6}
        onSubmit={confirm} onClose={() => setEnrolment(null)}>
        <Text>{t('account.setUpIntro')}</Text>
        {enrolment && (
          <>
            <Link href={enrolment.uri}>{t('account.openApp')}</Link>
            <Field label={t('account.secret')}><Text className={styles.secret}>{enrolment.secret}</Text></Field>
          </>
        )}
        <Field label={t('account.code')} validationMessage={codeError} required>
          <Input value={code} onChange={(_, d) => { setCode(d.value); setCodeError(null); }} autoComplete="one-time-code" inputMode="numeric" />
        </Field>
      </FormDialog>
      <OneTimeSecretDialog open={codes !== null} title={t('account.recoveryTitle')} value={codes ?? ''} download={recoveryFile(codes)} onClose={() => setCodes(null)} />
      <ConfirmDialog open={removing} title={t('account.turnOffTitle')} confirmLabel={t('account.turnOff')} danger onClose={() => setRemoving(false)}
        onConfirm={async () => {
          await api.DELETE('/api/v1/me/mfa/totp');
          await client.invalidateQueries({ queryKey: key(outsideWorkspace, 'me') });
        }}>
        <Text>{t('account.turnOffBody')}</Text>
      </ConfirmDialog>
    </div>
  );
}

function Passkeys() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const listKey = key(outsideWorkspace, 'me', 'passkeys');
  const passkeys = useQuery({ queryKey: listKey, queryFn: async ({ signal }) => (await api.GET('/api/v1/me/passkeys', { signal })).data! });
  const [naming, setNaming] = useState(false);
  const [name, setName] = useState('');
  const [removing, setRemoving] = useState<Passkey | null>(null);
  const [codes, setCodes] = useState<string | null>(null);
  const supported = passkeysSupported();
  const add = async (): Promise<boolean> => {
    try {
      const options = (await api.POST('/api/v1/me/passkeys/options')).data as PasskeyOptions;
      const attestation = await createAttestation(options);
      const made = (await api.POST('/api/v1/me/passkeys', { body: { name: name.trim(), attestation } })).data;
      // A first second factor comes with the recovery codes, shown once, as the authenticator app's are; their dialog opens once this one has closed.
      const recovery = made?.recoveryCodes ?? [];
      if (recovery.length > 0) setTimeout(() => setCodes(recovery.join('  ')), 0);
      await client.invalidateQueries({ queryKey: key(outsideWorkspace, 'me') });
      admitAgain(client);
      notify.success(t('account.passkeyAdded', { name: name.trim() }));
      return true;
    } catch (error) {
      if (wasDismissed(error)) return false;
      throw error;
    }
  };
  const columns: DataColumn<Passkey>[] = [
    { id: 'name', header: t('account.passkeyName'), sortValue: (p) => p.name, cell: (p) => <Text weight="semibold">{p.name}</Text> },
    { id: 'created', header: t('account.added'), sortValue: (p) => p.createdAt, cell: (p) => formatDate(p.createdAt) },
    { id: 'used', header: t('account.lastUsed'), cell: (p) => (p.lastUsedAt ? formatRelative(p.lastUsedAt) : t('account.never')) },
  ];
  return (
    <div className={styles.section}>
      <div className={styles.head}>
        <Text weight="semibold">{t('account.passkeys')}</Text>
        <Button icon={<PersonPasskeyRegular />} disabled={!supported} onClick={() => { setName(t('account.passkeyDefault')); setNaming(true); }}>
          {t('account.addPasskey')}
        </Button>
      </div>
      {!supported && <Text size={200} className={styles.muted}>{t('account.passkeysUnsupported')}</Text>}
      <DataTable label={t('account.passkeys')} columns={columns} rows={passkeys.data?.items} getRowId={(p) => p.id} rowLabel={(p) => p.name}
        isLoading={passkeys.isPending} error={passkeys.error ?? undefined} onRetry={() => void passkeys.refetch()}
        empty={<EmptyState icon={PersonPasskeyRegular} title={t('account.noPasskeys')} compact />}
        rowActions={(p) => [{ id: 'remove', label: t('account.removePasskey'), icon: <DeleteRegular />, danger: true, onSelect: () => setRemoving(p) }]} />
      <FormDialog open={naming} title={t('account.addPasskey')} submitLabel={t('account.makePasskey')} submitDisabled={name.trim() === ''} onSubmit={add} onClose={() => setNaming(false)}>
        <Field label={t('account.passkeyName')} hint={t('account.passkeyNameHint')} required>
          <Input value={name} onChange={(_, d) => setName(d.value)} />
        </Field>
      </FormDialog>
      <OneTimeSecretDialog open={codes !== null} title={t('account.recoveryTitle')} value={codes ?? ''} download={recoveryFile(codes)} onClose={() => setCodes(null)} />
      <ConfirmDialog open={removing !== null} title={t('account.removePasskeyTitle', { name: removing?.name ?? '' })} confirmLabel={t('account.removePasskey')} danger
        onClose={() => setRemoving(null)}
        onConfirm={async () => {
          if (!removing) return;
          await api.DELETE('/api/v1/me/passkeys/{passkey}', { params: { path: { passkey: removing.id } } });
          await client.invalidateQueries({ queryKey: listKey });
        }}>
        <Text>{t('account.removePasskeyBody')}</Text>
      </ConfirmDialog>
    </div>
  );
}

function Password() {
  const { t } = useTranslation();
  const styles = useStyles();
  const notify = useNotify();
  const [open, setOpen] = useState(false);
  const [current, setCurrent] = useState('');
  const [next, setNext] = useState('');
  const [errors, setErrors] = useState<{ currentPassword?: string | null; newPassword?: string | null }>({});
  const start = () => { setCurrent(''); setNext(''); setErrors({}); setOpen(true); };
  const change = async (): Promise<boolean> => {
    if (next.length < minimumPasswordLength) {
      setErrors({ newPassword: t('account.passwordShort', { n: minimumPasswordLength }) });
      return false;
    }
    try {
      await api.POST('/api/v1/me/password', { body: { currentPassword: current, newPassword: next } });
      setCurrent('');
      setNext('');
      notify.success(t('account.passwordChanged'));
      return true;
    } catch (error) {
      const placed = fieldProblems(error).filter((p) => p.field === 'currentPassword' || p.field === 'newPassword');
      if (placed.length > 0) {
        setErrors(Object.fromEntries(placed.map((p) => [p.field, p.message])));
        return false;
      }
      throw error;
    }
  };
  return (
    <section className={styles.section} aria-labelledby="password-heading">
      <Subtitle1 as="h2" id="password-heading">{t('account.password')}</Subtitle1>
      <div className={styles.factor}>
        <PasswordRegular fontSize={24} aria-hidden />
        <span className={styles.grow}>
          <Text weight="semibold">{t('account.password')}</Text>
          <Text size={200} className={styles.muted}>{t('account.passwordHint')}</Text>
        </span>
        <Button onClick={start}>{t('account.changePassword')}</Button>
      </div>
      <FormDialog open={open} title={t('account.changePassword')} submitLabel={t('account.changePassword')}
        submitDisabled={current === '' || next === ''} onSubmit={change} onClose={() => setOpen(false)}>
        <Field label={t('account.currentPassword')} validationMessage={errors.currentPassword ?? null} required>
          <Input type="password" autoComplete="current-password" value={current}
            onChange={(_, d) => { setCurrent(d.value); setErrors((e) => ({ ...e, currentPassword: null })); }} />
        </Field>
        <Field label={t('account.newPassword')} hint={t('account.newPasswordHint', { n: minimumPasswordLength })} validationMessage={errors.newPassword ?? null} required>
          <Input type="password" autoComplete="new-password" value={next}
            onChange={(_, d) => { setNext(d.value); setErrors((e) => ({ ...e, newPassword: null })); }} />
        </Field>
      </FormDialog>
    </section>
  );
}

/** New recovery codes, shown once; the old ones stop working. Only with a second factor, which the codes stand in for. */
function RecoveryCodes() {
  const { t } = useTranslation();
  const styles = useStyles();
  const mfa = useQuery({ queryKey: mfaKey, queryFn: async ({ signal }) => (await api.GET('/api/v1/me/mfa', { signal })).data! });
  const [confirming, setConfirming] = useState(false);
  const [codes, setCodes] = useState<string | null>(null);
  const enrolled = mfa.data?.enrolled === true;
  return (
    <div className={styles.factor}>
      <KeyMultipleRegular fontSize={24} aria-hidden />
      <span className={styles.grow}>
        <Text weight="semibold">{t('account.recoveryCodes')}</Text>
        <Text size={200} className={styles.muted}>{enrolled ? t('account.recoveryHint') : t('account.recoveryNeedsFactor')}</Text>
      </span>
      <Button disabled={!enrolled} onClick={() => setConfirming(true)}>{t('account.newCodes')}</Button>
      <ConfirmDialog open={confirming} title={t('account.newCodesTitle')} confirmLabel={t('account.newCodes')} onClose={() => setConfirming(false)}
        onConfirm={async () => {
          const made = (await api.POST('/api/v1/me/mfa/recovery-codes')).data!;
          // The codes' dialog opens once this one has closed: a dialog made while another is open stays hidden from screen readers.
          const shown = made.codes.join('  ');
          setTimeout(() => setCodes(shown), 0);
        }}>
        <Text>{t('account.newCodesBody')}</Text>
      </ConfirmDialog>
      <OneTimeSecretDialog open={codes !== null} title={t('account.recoveryTitle')} value={codes ?? ''} download={recoveryFile(codes)} onClose={() => setCodes(null)} />
    </div>
  );
}

function Sessions() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const navigate = useNavigate();
  const notify = useNotify();
  const listKey = key(outsideWorkspace, 'me', 'sessions');
  const sessions = useQuery({ queryKey: listKey, queryFn: async ({ signal }) => (await api.GET('/api/v1/me/sessions', { signal })).data! });
  const [everywhere, setEverywhere] = useState(false);
  const signOut = async (session: UserSession) => {
    try {
      await api.DELETE('/api/v1/me/sessions/{session}', { params: { path: { session: session.id } } });
      await client.invalidateQueries({ queryKey: listKey });
      notify.success(t('account.signedOutOne', { device: session.agent }));
    } catch (error) {
      notify.error(error);
    }
  };
  const columns: DataColumn<UserSession>[] = [
    {
      id: 'device', header: t('account.device'), sortValue: (s) => s.agent,
      cell: (s) => (
        <span>
          <Text weight="semibold">{s.agent}</Text>
          {s.current && <> <Badge appearance="tint" color="brand">{t('account.thisDevice')}</Badge></>}
        </span>
      ),
    },
    { id: 'address', header: t('account.address'), cell: (s) => s.address },
    { id: 'seen', header: t('account.lastSeen'), sortValue: (s) => s.lastSeenAt, cell: (s) => formatRelative(s.lastSeenAt) },
  ];
  return (
    <section className={styles.section} aria-labelledby="sessions-heading">
      <div className={styles.head}>
        <Subtitle1 as="h2" id="sessions-heading">{t('account.sessions')}</Subtitle1>
        <Button icon={<SignOutRegular />} onClick={() => setEverywhere(true)}>{t('account.signOutEverywhere')}</Button>
      </div>
      <DataTable label={t('account.sessions')} columns={columns} rows={sessions.data?.items} getRowId={(s) => s.id} rowLabel={(s) => s.agent}
        isLoading={sessions.isPending} error={sessions.error ?? undefined} onRetry={() => void sessions.refetch()} empty={null}
        rowActions={(s) => (s.current ? [] : [{ id: 'sign-out', label: t('account.signOutHere'), icon: <SignOutRegular />, onSelect: () => void signOut(s) }])} />
      <ConfirmDialog open={everywhere} title={t('account.signOutEverywhereTitle')} confirmLabel={t('account.signOutEverywhere')} danger onClose={() => setEverywhere(false)}
        onConfirm={async () => {
          await api.DELETE('/api/v1/me/sessions');
          client.clear();
          void navigate('/sign-in', { replace: true });
        }}>
        <Text>{t('account.signOutEverywhereBody')}</Text>
      </ConfirmDialog>
    </section>
  );
}

export default function AccountArea() {
  const { t } = useTranslation();
  const styles = useStyles();
  return (
    <Page title={t('area.account.title')}>
      <div className={styles.sections}>
        <Profile />
        <Password />
        <section className={styles.section} aria-labelledby="factors-heading">
          <Subtitle1 as="h2" id="factors-heading">{t('account.secondFactors')}</Subtitle1>
          <Authenticator />
          <Passkeys />
          <RecoveryCodes />
        </section>
        <NotificationSettings />
        <Sessions />
      </div>
    </Page>
  );
}
