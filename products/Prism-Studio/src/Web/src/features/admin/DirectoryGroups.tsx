// The directory's groups (L08, section 3.2; design 12, sections 6.12 and 6.13), for the operator: every group the identity providers sent, at
// sign-in or through SCIM, and Studio's own, with how many people each holds and the role it holds in each workspace that gave it one.
// Read-only here: a provider's group takes its name and members from the provider, and the role a group holds is each workspace's to give, in
// its Settings, under Members and groups; a role links there when the operator belongs to that workspace, and so can open it.
import { useQuery } from '@tanstack/react-query';
import { PeopleTeamRegular } from '@fluentui/react-icons';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink } from 'react-router';
import { api } from '@/api/client';
import { asDirectoryGroup, roleTextKey, type DirectoryGroup } from '@/api/directory';
import { key, outsideWorkspace } from '@/api/keys';
import { formatNumber } from '@/lib/format';
import { useSignedIn } from '@/lib/session';
import { DataTable, type DataColumn } from '@/ui/DataTable';
import { Badge, makeStyles, Text, tokens } from '@/ui/primitives';
import { EmptyState } from '@/ui/States';

const useStyles = makeStyles({
  intro: { display: 'block', maxWidth: '72ch', marginBlockEnd: tokens.spacingVerticalM },
  mono: { fontFamily: tokens.fontFamilyMonospace, overflowWrap: 'anywhere' },
  roles: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXXS },
  muted: { color: tokens.colorNeutralForeground3 },
});

export function DirectoryGroups() {
  const { t } = useTranslation();
  const styles = useStyles();
  const mine = useSignedIn().workspaces;
  const groups = useQuery({
    queryKey: key(outsideWorkspace, 'groups', 'directory'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/admin/groups', { signal })).data!.map(asDirectoryGroup),
  });
  const columns: DataColumn<DirectoryGroup>[] = [
    { id: 'name', header: t('admin.groups.name'), sortValue: (g) => g.name, cell: (g) => <Text weight="semibold">{g.name}</Text> },
    {
      id: 'source', header: t('admin.groups.source'), sortValue: (g) => (g.externalId === null ? 1 : 0), width: 180,
      cell: (g) => <Badge appearance="outline" color="informative">{g.externalId === null ? t('members.local') : t('members.fromProvider')}</Badge>,
    },
    { id: 'externalId', header: t('admin.groups.externalId'), cell: (g) => (g.externalId === null ? '—' : <span className={styles.mono}>{g.externalId}</span>) },
    { id: 'members', header: t('admin.groups.members'), align: 'end', sortValue: (g) => g.members, cell: (g) => formatNumber(g.members), width: 120 },
    {
      id: 'roles', header: t('admin.groups.roles'), sortValue: (g) => g.roles.length, minWidth: 220,
      cell: (g) => (g.roles.length === 0 ? <span className={styles.muted}>{t('admin.groups.noRole')}</span> : (
        <ul className={styles.roles}>
          {g.roles.map((r) => {
            const known = roleTextKey(r.role);
            const text = t('admin.groups.roleIn', { role: known ? t(known) : r.role, workspace: r.name });
            return <li key={r.workspace}>{mine.some((w) => w.slug === r.workspace) ? <RouterLink to={`/w/${r.workspace}/settings/members`}>{text}</RouterLink> : text}</li>;
          })}
        </ul>
      )),
    },
  ];
  return (
    <div>
      <Text className={styles.intro}>{t('admin.groups.intro')}</Text>
      <DataTable label={t('admin.groups.title')} columns={columns} rows={groups.data} getRowId={(g) => g.id} isLoading={groups.isPending} error={groups.error ?? undefined}
        onRetry={() => void groups.refetch()} defaultSort={{ column: 'name', direction: 'ascending' }}
        empty={<EmptyState icon={PeopleTeamRegular} title={t('admin.groups.empty')} body={t('admin.groups.emptyBody')} compact />} />
    </div>
  );
}
