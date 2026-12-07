import { Button, Field, Input, Text, Title2, makeStyles, tokens } from '@fluentui/react-components';
import { useState, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';

import { useAdminQuotas, useSetQuota, type Quota } from '@/api/dataLifecycle';
import { fieldErrors, messageOf } from '@/api/hooks';
import { ErrorState, validation } from '@/components';
import { currentFormat } from '@/i18n/format';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  form: { display: 'flex', columnGap: tokens.spacingHorizontalM, alignItems: 'flex-end', flexWrap: 'wrap' },
  row: { display: 'flex', columnGap: tokens.spacingHorizontalM, alignItems: 'flex-end', flexWrap: 'wrap' },
});

const kindKeys = {
  storage: 'quotas.kinds.storage',
  documents: 'quotas.kinds.documents',
  pagesPerMonth: 'quotas.kinds.pagesPerMonth',
  tokensPerMonth: 'quotas.kinds.tokensPerMonth',
  concurrentRuns: 'quotas.kinds.concurrentRuns',
} as const;

function kindKey(kind: string) {
  return Object.hasOwn(kindKeys, kind) ? kindKeys[kind as keyof typeof kindKeys] : undefined;
}

function limitOf(text: string): number | null {
  return text.trim() === '' ? null : Number(text);
}

/** The limits of one quota of the workspace, which the administrator sets or clears. */
function QuotaRow({ workspace, quota }: { readonly workspace: string; readonly quota: Quota }) {
  const { t } = useTranslation('settings');
  const styles = useStyles();
  const set = useSetQuota(workspace);
  const [soft, setSoft] = useState(quota.overridden ? String(quota.softLimit ?? '') : '');
  const [hard, setHard] = useState(quota.overridden ? String(quota.hardLimit ?? '') : '');
  const key = kindKey(quota.kind);
  const name = key ? t(key) : quota.kind;
  const errors = fieldErrors(set.error);
  return (
    <form
      className={styles.row}
      aria-label={name}
      noValidate
      onSubmit={(event: SubmitEvent) => {
        event.preventDefault();
        set.mutate({ kind: quota.kind, softLimit: limitOf(soft), hardLimit: limitOf(hard) });
      }}
    >
      <Text weight="semibold">{name}</Text>
      <Text>{t('quotas.usedOf', { used: currentFormat().number(Number(quota.used)) })}</Text>
      <Field label={t('quotas.soft')} {...validation(errors.softLimit)}>
        <Input
          type="number"
          min={0}
          value={soft}
          placeholder={quota.overridden ? undefined : String(quota.softLimit ?? '')}
          onChange={(_, data) => {
            setSoft(data.value);
          }}
        />
      </Field>
      <Field label={t('quotas.hard')}>
        <Input
          type="number"
          min={0}
          value={hard}
          placeholder={quota.overridden ? undefined : String(quota.hardLimit ?? '')}
          onChange={(_, data) => {
            setHard(data.value);
          }}
        />
      </Field>
      <Button type="submit" disabled={set.isPending}>
        {t('quotas.save')}
      </Button>
      {set.error && !errors.softLimit ? <Text role="alert">{messageOf(set.error)}</Text> : null}
    </form>
  );
}

/**
 * The quotas of a workspace (FR-ADM-007), for platform administrators: its use of each, and the soft and hard limits it
 * has of its own; a limit left empty is the platform's default.
 */
export function QuotasPage() {
  const { t } = useTranslation('settings');
  const styles = useStyles();
  const [typed, setTyped] = useState('');
  const [workspace, setWorkspace] = useState('');
  const quotas = useAdminQuotas(workspace);
  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('quotas.adminTitle')}</Title2>
      <Text>{t('quotas.adminIntro')}</Text>
      <form
        className={styles.form}
        noValidate
        onSubmit={(event: SubmitEvent) => {
          event.preventDefault();
          setWorkspace(typed.trim());
        }}
      >
        <Field label={t('quotas.workspace')}>
          <Input
            value={typed}
            onChange={(_, data) => {
              setTyped(data.value);
            }}
          />
        </Field>
        <Button type="submit" appearance="primary" disabled={typed.trim() === ''}>
          {t('quotas.show')}
        </Button>
      </form>
      {quotas.error ? <ErrorState title={t('quotas.error')} error={quotas.error} /> : null}
      {quotas.data?.quotas.map((quota) => (
        <QuotaRow
          key={`${workspace}:${quota.kind}:${quota.softLimit ?? ''}:${quota.hardLimit ?? ''}`}
          workspace={workspace}
          quota={quota}
        />
      ))}
    </main>
  );
}
