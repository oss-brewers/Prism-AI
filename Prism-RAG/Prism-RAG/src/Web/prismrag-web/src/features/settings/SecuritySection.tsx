import {
  Button,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Text,
  Title2,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useState, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';

import { fieldErrors, messageOf } from '@/api/hooks';
import {
  useBeginTotp,
  useConfirmTotp,
  useDisableTotp,
  useMfaStatus,
  useRegenerateRecoveryCodes,
  useRegisterPasskey,
  useRemovePasskey,
  type Passkey,
  type TotpEnrolment,
} from '@/api/mfa';
import { ConfirmDialog, CopyField, DataGrid, ErrorState, validation } from '@/components';
import { currentFormat } from '@/i18n/format';
import { passkeysSupported } from '@/lib/webauthn';

const useStyles = makeStyles({
  section: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM, maxWidth: '640px' },
  form: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM, maxWidth: '480px' },
  row: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'flex-end',
    columnGap: tokens.spacingHorizontalM,
    rowGap: tokens.spacingVerticalS,
  },
  codes: {
    display: 'grid',
    gridTemplateColumns: 'repeat(2, max-content)',
    columnGap: tokens.spacingHorizontalXXL,
    rowGap: tokens.spacingVerticalXS,
    fontFamily: tokens.fontFamilyMonospace,
    margin: 0,
    padding: 0,
    listStyleType: 'none',
  },
  error: { color: tokens.colorPaletteRedForeground1 },
});

/**
 * The account's second factors (FR-ID-005): an authenticator app, set up by typing its secret or the URI a QR code
 * would carry and confirming a code; passkeys, registered and removed; and the recovery codes, shown once when the
 * first second factor is set up or when new ones are made. A workspace may require a second factor of its members.
 */
export function SecuritySection() {
  const { t } = useTranslation('settings');
  const styles = useStyles();
  const status = useMfaStatus();
  const [codes, setCodes] = useState<readonly string[] | undefined>();

  return (
    <section className={styles.section} aria-labelledby="account-security">
      <Title2 as="h2" id="account-security">
        {t('security.title')}
      </Title2>
      <Text as="p">{t('security.explain')}</Text>
      {status.error ? <ErrorState title={t('security.error')} error={status.error} /> : null}
      {status.data ? (
        <MessageBar intent={status.data.hasSecondFactor ? 'success' : 'warning'}>
          <MessageBarBody>{status.data.hasSecondFactor ? t('security.on') : t('security.off')}</MessageBarBody>
        </MessageBar>
      ) : null}
      {codes ? (
        <RecoveryCodesShown
          codes={codes}
          onDone={() => {
            setCodes(undefined);
          }}
        />
      ) : null}
      {status.data ? (
        <>
          <TotpPart enabled={status.data.totpEnabled} onCodes={setCodes} />
          <PasskeyPart passkeys={status.data.passkeys} onCodes={setCodes} />
          <RecoveryPart
            left={Number(status.data.recoveryCodesLeft)}
            enabled={status.data.hasSecondFactor}
            onCodes={setCodes}
          />
        </>
      ) : null}
    </section>
  );
}

/** The recovery codes, shown this once: the user keeps them somewhere safe. */
function RecoveryCodesShown({ codes, onDone }: { readonly codes: readonly string[]; readonly onDone: () => void }) {
  const { t } = useTranslation('settings');
  const styles = useStyles();
  return (
    <div className={styles.section} role="status">
      <Title3 as="h3">{t('security.recovery.shownTitle')}</Title3>
      <Text as="p">{t('security.recovery.shownExplain')}</Text>
      <ul className={styles.codes} aria-label={t('security.recovery.list')}>
        {codes.map((code) => (
          <li key={code}>{code}</li>
        ))}
      </ul>
      <CopyField label={t('security.recovery.copy')} value={codes.join('\n')} />
      <Button onClick={onDone}>{t('security.recovery.saved')}</Button>
    </div>
  );
}

function TotpPart({
  enabled,
  onCodes,
}: {
  readonly enabled: boolean;
  readonly onCodes: (codes: readonly string[]) => void;
}) {
  const { t } = useTranslation('settings');
  const styles = useStyles();
  const begin = useBeginTotp();
  const confirm = useConfirmTotp();
  const disable = useDisableTotp();
  const [enrolment, setEnrolment] = useState<TotpEnrolment | undefined>();
  const [code, setCode] = useState('');
  const [disabling, setDisabling] = useState(false);
  const errors = fieldErrors(confirm.error);

  return (
    <div className={styles.section}>
      <Title3 as="h3">{t('security.totp.title')}</Title3>
      {begin.error ? <ErrorState title={t('security.error')} error={begin.error} /> : null}
      {enabled && !enrolment ? (
        <div className={styles.row}>
          <Text>{t('security.totp.enabled')}</Text>
          <Button
            onClick={() => {
              setDisabling(true);
            }}
          >
            {t('security.totp.remove')}
          </Button>
        </div>
      ) : null}
      {!enabled && !enrolment ? (
        <Button
          appearance="primary"
          disabled={begin.isPending}
          onClick={() => {
            begin.mutate(undefined, {
              onSuccess: (started) => {
                setEnrolment(started);
              },
            });
          }}
        >
          {t('security.totp.setUp')}
        </Button>
      ) : null}
      {enrolment ? (
        <form
          className={styles.form}
          noValidate
          onSubmit={(event: SubmitEvent) => {
            event.preventDefault();
            confirm.mutate(code, {
              onSuccess: (done) => {
                setEnrolment(undefined);
                setCode('');
                if (done?.recoveryCodes) {
                  onCodes(done.recoveryCodes);
                }
              },
            });
          }}
        >
          <Text as="p">{t('security.totp.scan')}</Text>
          <CopyField label={t('security.totp.secret')} value={enrolment.secret} />
          <CopyField label={t('security.totp.uri')} value={enrolment.otpAuthUri} />
          <Field
            label={t('security.totp.code')}
            hint={t('security.totp.codeHint')}
            required
            {...validation(errors.code)}
          >
            <Input
              inputMode="numeric"
              autoComplete="one-time-code"
              value={code}
              onChange={(_, data) => {
                setCode(data.value);
              }}
            />
          </Field>
          {confirm.error && Object.keys(errors).length === 0 ? (
            <Text className={styles.error} role="alert">
              {messageOf(confirm.error)}
            </Text>
          ) : null}
          <div className={styles.row}>
            <Button type="submit" appearance="primary" disabled={code.trim().length === 0 || confirm.isPending}>
              {t('security.totp.confirm')}
            </Button>
            <Button
              onClick={() => {
                setEnrolment(undefined);
              }}
            >
              {t('security.cancel')}
            </Button>
          </div>
        </form>
      ) : null}
      <ConfirmDialog
        open={disabling}
        title={t('security.totp.remove')}
        message={t('security.totp.removeMessage')}
        confirmLabel={t('security.totp.remove')}
        busy={disable.isPending}
        onCancel={() => {
          setDisabling(false);
        }}
        onConfirm={() => {
          disable.mutate(undefined, {
            onSettled: () => {
              setDisabling(false);
            },
          });
        }}
      />
    </div>
  );
}

function PasskeyPart({
  passkeys,
  onCodes,
}: {
  readonly passkeys: readonly Passkey[];
  readonly onCodes: (codes: readonly string[]) => void;
}) {
  const { t } = useTranslation('settings');
  const styles = useStyles();
  const register = useRegisterPasskey();
  const remove = useRemovePasskey();
  const [name, setName] = useState('');
  const [removing, setRemoving] = useState<Passkey | undefined>();
  const supported = passkeysSupported();

  return (
    <div className={styles.section}>
      <Title3 as="h3">{t('security.passkeys.title')}</Title3>
      {passkeys.length > 0 ? (
        <DataGrid<Passkey>
          label={t('security.passkeys.title')}
          items={[...passkeys]}
          rowKey={(passkey) => passkey.id}
          columns={[
            { key: 'name', header: t('security.passkeys.name'), render: (passkey) => passkey.name },
            {
              key: 'created',
              header: t('security.passkeys.created'),
              render: (passkey) => currentFormat().dateTime(passkey.createdAt),
            },
            {
              key: 'used',
              header: t('security.passkeys.lastUsed'),
              render: (passkey) =>
                passkey.lastUsedAt ? currentFormat().dateTime(passkey.lastUsedAt) : t('security.passkeys.never'),
            },
            {
              key: 'actions',
              header: t('actions'),
              render: (passkey) => (
                <Button
                  size="small"
                  aria-label={t('security.passkeys.removeOf', { name: passkey.name })}
                  onClick={() => {
                    setRemoving(passkey);
                  }}
                >
                  {t('security.passkeys.remove')}
                </Button>
              ),
            },
          ]}
        />
      ) : (
        <Text>{t('security.passkeys.none')}</Text>
      )}
      {supported ? (
        <form
          className={styles.row}
          noValidate
          onSubmit={(event: SubmitEvent) => {
            event.preventDefault();
            register.mutate(name, {
              onSuccess: (done) => {
                setName('');
                if (done?.recoveryCodes) {
                  onCodes(done.recoveryCodes);
                }
              },
            });
          }}
        >
          <Field label={t('security.passkeys.name')} hint={t('security.passkeys.nameHint')}>
            <Input
              value={name}
              onChange={(_, data) => {
                setName(data.value);
              }}
            />
          </Field>
          <Button type="submit" appearance="primary" disabled={register.isPending}>
            {t('security.passkeys.add')}
          </Button>
        </form>
      ) : (
        <Text>{t('security.passkeys.unsupported')}</Text>
      )}
      {register.error ? <ErrorState title={t('security.passkeys.failed')} error={register.error} /> : null}
      <ConfirmDialog
        open={removing !== undefined}
        title={t('security.passkeys.remove')}
        message={t('security.passkeys.removeMessage', { name: removing?.name ?? '' })}
        confirmLabel={t('security.passkeys.remove')}
        busy={remove.isPending}
        onCancel={() => {
          setRemoving(undefined);
        }}
        onConfirm={() => {
          if (removing) {
            remove.mutate(removing.id, {
              onSettled: () => {
                setRemoving(undefined);
              },
            });
          }
        }}
      />
    </div>
  );
}

function RecoveryPart({
  left,
  enabled,
  onCodes,
}: {
  readonly left: number;
  readonly enabled: boolean;
  readonly onCodes: (codes: readonly string[]) => void;
}) {
  const { t } = useTranslation('settings');
  const styles = useStyles();
  const regenerate = useRegenerateRecoveryCodes();
  if (!enabled) {
    return null;
  }

  return (
    <div className={styles.section}>
      <Title3 as="h3">{t('security.recovery.title')}</Title3>
      <Text>{t('security.recovery.left', { left })}</Text>
      {regenerate.error ? <ErrorState title={t('security.error')} error={regenerate.error} /> : null}
      <Button
        disabled={regenerate.isPending}
        onClick={() => {
          regenerate.mutate(undefined, {
            onSuccess: (renewed) => {
              if (renewed) {
                onCodes(renewed.codes);
              }
            },
          });
        }}
      >
        {t('security.recovery.regenerate')}
      </Button>
    </div>
  );
}
