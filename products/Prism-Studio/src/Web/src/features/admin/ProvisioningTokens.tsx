// Provisioning tokens (L08, section 3.2; design 12, section 6.13), for the operator: the tokens an identity provider calls Studio's SCIM
// endpoints with, to make, change and remove users and groups. The SCIM address the identity provider needs is on the page at all times,
// with Copy (a server from before that route answers 404, and the address is then only in a new token's dialog). A new token is shown once,
// in its dialog alone, with the address beside it, and dropped when the dialog closes (L10, section 12); Studio keeps only its hash, so the
// list shows a prefix. Revoke asks first: the provider's next call with the token is refused. A revoked token stays in the list, as the
// record of it.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AddRegular, CopyRegular, DeleteRegular, KeyRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { asProvisioningToken, endOfDay, type ProvisioningToken } from '@/api/directory';
import { isMissingRoute } from '@/api/hooks/system';
import { key, outsideWorkspace } from '@/api/keys';
import { fieldProblems } from '@/forms/serverErrors';
import { formatDate, formatDateTime, formatRelative } from '@/lib/format';
import { DataTable, type DataColumn } from '@/ui/DataTable';
import { ConfirmDialog, FormDialog, OneTimeSecretDialog } from '@/ui/Dialogs';
import { Button, Caption1, Field, Input, makeStyles, Text, tokens } from '@/ui/primitives';
import { StatusBadge } from '@/ui/StatusBadge';
import { EmptyState, ErrorState } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({
  head: { display: 'flex', alignItems: 'start', justifyContent: 'space-between', gap: tokens.spacingHorizontalM, flexWrap: 'wrap', marginBlockEnd: tokens.spacingVerticalM },
  intro: { maxWidth: '72ch' },
  muted: { color: tokens.colorNeutralForeground3 },
  mono: { fontFamily: tokens.fontFamilyMonospace },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end' },
  grow: { flexGrow: 1 },
  address: { display: 'grid', gap: tokens.spacingVerticalXS, maxWidth: '72ch', marginBlockEnd: tokens.spacingVerticalL },
});

const listKey = key(outsideWorkspace, 'keys', 'provisioning');

/** The SCIM address, read-only, with Copy: on the page, and beside a new token in its dialog. */
function ScimAddress({ address }: { address: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [copied, setCopied] = useState(false);
  return (
    <div className={styles.row}>
      <Field label={t('admin.tokens.address')} className={styles.grow}>
        <Input value={address} readOnly className={styles.mono} onFocus={(e) => e.currentTarget.select()} />
      </Field>
      <Button icon={<CopyRegular />} aria-label={copied ? t('admin.tokens.addressCopied') : t('admin.tokens.copyAddress')} onClick={() => {
        void navigator.clipboard?.writeText(address).then(() => setCopied(true), () => setCopied(false));
      }}>
        {copied ? t('common.copied') : t('common.copy')}
      </Button>
    </div>
  );
}

/** The token just made: its secret and the address that goes with it. It lives in the page's state until its dialog closes, and nowhere else. */
interface Made {
  secret: string;
  address: string;
}

export function ProvisioningTokens() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const list = useQuery({
    queryKey: listKey,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/admin/scim/tokens', { signal })).data!.map((token) => asProvisioningToken(token)),
  });
  const [making, setMaking] = useState(false);
  const [name, setName] = useState('');
  const [expires, setExpires] = useState('');
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [made, setMade] = useState<Made | null>(null);
  const [revoking, setRevoking] = useState<ProvisioningToken | null>(null);
  const scim = useQuery({
    queryKey: key(outsideWorkspace, 'provisioning', 'scim'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/admin/scim', { signal })).data!.scimBaseUrl,
  });

  const make = useMutation({
    mutationFn: async () => {
      const expiresAt = endOfDay(expires);
      return (await api.POST('/api/v1/admin/scim/tokens', { body: { name: name.trim(), ...(expiresAt ? { expiresAt } : {}) } })).data!;
    },
    onSuccess: (answer) => {
      setMade({ secret: answer.secret, address: answer.scimBaseUrl });
      void client.invalidateQueries({ queryKey: listKey });
    },
  });
  const open = () => { setName(''); setExpires(''); setErrors({}); setMaking(true); };
  const invalid = (field: string) => (errors[field] ? { validationMessage: errors[field], validationState: 'error' as const } : {});

  const columns: DataColumn<ProvisioningToken>[] = [
    {
      id: 'name', header: t('admin.tokens.name'), sortValue: (token) => token.name,
      cell: (token) => <><Text weight="semibold">{token.name}</Text><Caption1 block className={styles.muted}>{t('admin.tokens.prefix', { prefix: token.prefix })}</Caption1></>,
    },
    {
      id: 'state', header: t('admin.tokens.state'), sortValue: (token) => token.state, width: 140,
      cell: (token) => (token.state === 'revoked'
        ? <span title={token.revokedAt ? formatDateTime(token.revokedAt) : undefined}><StatusBadge status="disabled" label={t('admin.tokens.revoked')} /></span>
        : <StatusBadge status={token.state} />),
    },
    { id: 'created', header: t('admin.tokens.created'), sortValue: (token) => token.createdAt, cell: (token) => <span title={formatDateTime(token.createdAt)}>{formatRelative(token.createdAt)}</span> },
    { id: 'expires', header: t('admin.tokens.expires'), sortValue: (token) => token.expiresAt ?? '9999', cell: (token) => (token.expiresAt ? formatDate(token.expiresAt) : t('admin.tokens.never')) },
    {
      id: 'lastUsed', header: t('admin.tokens.lastUsed'), sortValue: (token) => token.lastUsedAt ?? '',
      cell: (token) => (token.lastUsedAt ? <span title={formatDateTime(token.lastUsedAt)}>{formatRelative(token.lastUsedAt)}</span> : t('admin.tokens.neverUsed')),
    },
  ];

  return (
    <div>
      <div className={styles.head}>
        <Text className={styles.intro}>{t('admin.tokens.intro')}</Text>
        <Button icon={<AddRegular />} onClick={open}>{t('admin.tokens.make')}</Button>
      </div>
      {scim.data !== undefined && (
        <div className={styles.address}>
          <ScimAddress address={scim.data} />
          <Caption1 className={styles.muted}>{t('admin.tokens.addressHint')}</Caption1>
        </div>
      )}
      {/* The address alone could not be read: said in place, the tokens still show. A refusal of both is said once, by the list. */}
      {scim.error !== null && !isMissingRoute(scim.error) && list.error === null && <ErrorState error={scim.error} compact onRetry={() => void scim.refetch()} />}
      <DataTable label={t('admin.tokens.title')} columns={columns} rows={list.data} getRowId={(token) => token.id} isLoading={list.isPending} error={list.error ?? undefined}
        onRetry={() => void list.refetch()} rowLabel={(token) => token.name}
        empty={<EmptyState icon={KeyRegular} title={t('admin.tokens.empty')} body={t('admin.tokens.emptyBody')} compact />}
        rowActions={(token) => [{
          id: 'revoke', label: t('admin.tokens.revoke'), icon: <DeleteRegular />, danger: true, onSelect: () => setRevoking(token),
          disabled: token.state === 'revoked', ...(token.state === 'revoked' ? { disabledReason: t('admin.tokens.alreadyRevoked') } : {}),
        }]} />
      <FormDialog open={making} title={t('admin.tokens.make')} submitLabel={t('admin.tokens.makeSubmit')} submitDisabled={name.trim() === ''} onClose={() => setMaking(false)}
        onSubmit={async () => {
          if (expires !== '' && endOfDay(expires) === undefined) { setErrors({ expiresAt: t('admin.tokens.expiresInvalid') }); return false; }
          try {
            await make.mutateAsync();
            return true;
          } catch (e) {
            const found = Object.fromEntries(fieldProblems(e).filter((p) => ['name', 'expiresAt'].includes(p.field)).map((p) => [p.field, p.message]));
            if (Object.keys(found).length === 0) throw e;
            setErrors(found);
            return false;
          }
        }}>
        <Field label={t('admin.tokens.name')} hint={t('admin.tokens.nameHint')} required {...invalid('name')}>
          <Input value={name} maxLength={100} onChange={(_, d) => { setName(d.value); setErrors({}); }} />
        </Field>
        <Field label={t('admin.tokens.expiresOn')} hint={t('admin.tokens.expiresHint')} {...invalid('expiresAt')}>
          <Input type="date" value={expires} onChange={(_, d) => { setExpires(d.value); setErrors({}); }} />
        </Field>
      </FormDialog>
      <OneTimeSecretDialog open={made !== null} title={t('admin.tokens.newTitle')} value={made?.secret ?? ''} onClose={() => setMade(null)}>
        {/* Mounted anew for each token's dialog, so that "Copied" of one is not said in the next. */}
        <ScimAddress key={made === null ? 'closed' : 'open'} address={made?.address ?? ''} />
        <Caption1 className={styles.muted}>{t('admin.tokens.addressHint')}</Caption1>
      </OneTimeSecretDialog>
      <ConfirmDialog open={revoking !== null} title={t('admin.tokens.revokeTitle', { name: revoking?.name ?? '' })} confirmLabel={t('admin.tokens.revokeConfirm')} danger
        onClose={() => setRevoking(null)}
        onConfirm={async () => {
          if (!revoking) return;
          await api.DELETE('/api/v1/admin/scim/tokens/{tokenId}', { params: { path: { tokenId: revoking.id } } });
          await client.invalidateQueries({ queryKey: listKey });
          notify.success(t('admin.tokens.revokedDone', { name: revoking.name }));
        }}>
        <Text>{t('admin.tokens.revokeBody')}</Text>
      </ConfirmDialog>
    </div>
  );
}
