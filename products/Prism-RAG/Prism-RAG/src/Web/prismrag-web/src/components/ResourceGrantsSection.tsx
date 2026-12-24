import { Button, Dropdown, Field, Input, Option, Text, Title3, makeStyles, tokens } from '@fluentui/react-components';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useSessionStore } from '@/api/client';
import { type GrantableKind, grantRoles, useGrant, useGrantableGroups, useGrants, useRevokeGrant } from '@/api/grants';
import { messageOf, useMembers } from '@/api/hooks';

const useStyles = makeStyles({
  panel: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    padding: tokens.spacingHorizontalM,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap' },
  list: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    margin: 0,
    padding: 0,
    listStyle: 'none',
  },
  item: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
});

type PrincipalKind = 'user' | 'group';

/**
 * The explicit grants of a resource (FR-ID-024): who holds which role on it beyond its sharing scope, granting a member of
 * the workspace or a provisioned group a role, changing one by granting again, and revoking. Shown to those who may change
 * the resource's sharing scope, who alone may manage its grants.
 */
export function ResourceGrantsSection({ kind, id }: { readonly kind: GrantableKind; readonly id: string }) {
  const styles = useStyles();
  const { t } = useTranslation('settings');
  const workspace = useSessionStore((state) => state.workspace);
  const grants = useGrants(kind, id);
  const grant = useGrant(kind, id);
  const revoke = useRevokeGrant(kind, id);
  const members = useMembers(workspace ?? '');
  const [principalKind, setPrincipalKind] = useState<PrincipalKind>('user');
  const [search, setSearch] = useState('');
  const groups = useGrantableGroups(search, principalKind === 'group');
  const [principal, setPrincipal] = useState<string | undefined>();
  const [role, setRole] = useState<(typeof grantRoles)[number]>('viewer');
  const [error, setError] = useState<string | undefined>();

  const choices =
    principalKind === 'user'
      ? (members.data ?? []).map((member) => ({
          value: member.userId,
          label: `${member.displayName} <${member.email}>`,
        }))
      : (groups.data ?? []).map((group) => ({ value: group.id, label: group.displayName }));

  // Only who may change the resource's sharing scope reads its grants; for anyone else the section is not there.
  if (grants.isError) {
    return null;
  }

  return (
    <section className={styles.panel} aria-label={t('grants.title')}>
      <Title3 as="h2">{t('grants.title')}</Title3>
      <Text>{t('grants.description')}</Text>
      {grants.data?.length === 0 ? <Text>{t('grants.none')}</Text> : null}
      <ul className={styles.list} aria-label={t('grants.list')}>
        {grants.data?.map((item) => (
          <li key={item.id} className={styles.item}>
            <Text weight="semibold">{item.principalName}</Text>
            <Text>{t(item.principalKind === 'group' ? 'grants.group' : 'grants.user')}</Text>
            <Text>{t(`grants.roles.${item.role}`, { defaultValue: item.role })}</Text>
            <Button
              size="small"
              aria-label={t('grants.revokeOf', { name: item.principalName })}
              onClick={() => {
                setError(undefined);
                revoke.mutate(item.id, {
                  onError: (failure) => {
                    setError(messageOf(failure));
                  },
                });
              }}
            >
              {t('grants.revoke')}
            </Button>
          </li>
        ))}
      </ul>
      <div className={styles.row}>
        <Field label={t('grants.principalKind')}>
          <Dropdown
            value={t(principalKind === 'group' ? 'grants.group' : 'grants.user')}
            selectedOptions={[principalKind]}
            onOptionSelect={(_, data) => {
              setPrincipalKind(data.optionValue === 'group' ? 'group' : 'user');
              setPrincipal(undefined);
            }}
          >
            <Option value="user">{t('grants.user')}</Option>
            <Option value="group">{t('grants.group')}</Option>
          </Dropdown>
        </Field>
        {principalKind === 'group' ? (
          <Field label={t('grants.searchGroups')}>
            <Input
              value={search}
              onChange={(_, data) => {
                setSearch(data.value);
              }}
            />
          </Field>
        ) : null}
        <Field label={t('grants.principal')}>
          <Dropdown
            value={choices.find((choice) => choice.value === principal)?.label ?? ''}
            selectedOptions={principal ? [principal] : []}
            onOptionSelect={(_, data) => {
              setPrincipal(data.optionValue);
            }}
          >
            {choices.map((choice) => (
              <Option key={choice.value} value={choice.value}>
                {choice.label}
              </Option>
            ))}
          </Dropdown>
        </Field>
        <Field label={t('grants.role')}>
          <Dropdown
            value={t(`grants.roles.${role}`)}
            selectedOptions={[role]}
            onOptionSelect={(_, data) => {
              const chosen = grantRoles.find((candidate) => candidate === data.optionValue);
              if (chosen) {
                setRole(chosen);
              }
            }}
          >
            {grantRoles.map((candidate) => (
              <Option key={candidate} value={candidate}>
                {t(`grants.roles.${candidate}`)}
              </Option>
            ))}
          </Dropdown>
        </Field>
        <Button
          appearance="primary"
          disabled={!principal || grant.isPending}
          onClick={() => {
            setError(undefined);
            grant.mutate(
              { principalKind, principalId: principal ?? '', role },
              {
                onSuccess: () => {
                  setPrincipal(undefined);
                },
                onError: (failure) => {
                  setError(messageOf(failure));
                },
              },
            );
          }}
        >
          {t('grants.grant')}
        </Button>
      </div>
      {error ? <Text role="alert">{error}</Text> : null}
    </section>
  );
}
