// Accounts in Admin (design 12, section 6.13; L08, section 2), for the operator: every account of the deployment, searched by name or
// address on the server and paged, with its state, whether it is an operator, its second factors, its last sign-in and its workspaces; and
// one account's page, with its workspaces and roles and its open sessions. An operator does not make accounts or set passwords. What stops
// something working is confirmed first, and says what stops: disabling, resetting the second factor, ending sessions, and making an account
// an operator or no longer one (both end its sessions); deleting cannot be undone and starts the erasure of the person's data, so it asks
// for the account's address. Enabling is not confirmed. The changes that would lock an operator out of their own account are not offered
// on it: the server refuses them, and another operator makes them. The server's other refusals (the last active operator, an account that
// alone owns a workspace) are said in the dialog that asked.
import { useInfiniteQuery, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  ArrowLeftRegular, DeleteRegular, KeyResetRegular, PeopleRegular, PersonAvailableRegular, PersonProhibitedRegular, ShieldAddRegular, ShieldDismissRegular,
  SignOutRegular,
} from '@fluentui/react-icons';
import { useRef, useState, type ReactElement, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, useNavigate, useParams } from 'react-router';
import { api } from '@/api/client';
import { asAdminUser, roleTextKey, type AdminUser } from '@/api/directory';
import { key, outsideWorkspace } from '@/api/keys';
import { isApiError } from '@/api/problems';
import { formatDateTime, formatNumber, formatRelative } from '@/lib/format';
import { useSignedIn } from '@/lib/session';
import { useClearUrlState, useUrlState } from '@/lib/urlState';
import { DataTable, type DataColumn } from '@/ui/DataTable';
import { ConfirmDialog, TypeToConfirmDialog } from '@/ui/Dialogs';
import { FilterBar } from '@/ui/FilterBar';
import type { MenuAction } from '@/ui/Menus';
import { Badge, Button, Caption1, makeStyles, MessageBar, MessageBarBody, MessageBarTitle, Subtitle1, Subtitle2, Text, tokens } from '@/ui/primitives';
import { StatusBadge } from '@/ui/StatusBadge';
import { EmptyState, ErrorState, SkeletonBlock } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({
  intro: { display: 'block', maxWidth: '72ch', marginBlockEnd: tokens.spacingVerticalM },
  bar: { display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: tokens.spacingHorizontalM, flexWrap: 'wrap', marginBlockEnd: tokens.spacingVerticalM },
  muted: { color: tokens.colorNeutralForeground3 },
  name: { display: 'inline-flex', alignItems: 'center', gap: tokens.spacingHorizontalXS, flexWrap: 'wrap' },
  address: { overflowWrap: 'anywhere' },
  back: { display: 'inline-flex', alignItems: 'center', gap: tokens.spacingHorizontalXS, marginBlockEnd: tokens.spacingVerticalM },
  head: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, flexWrap: 'wrap', marginBlockEnd: tokens.spacingVerticalS },
  title: { margin: 0, overflowWrap: 'anywhere' },
  hint: { display: 'block', maxWidth: '72ch', marginBlockEnd: tokens.spacingVerticalM },
  actions: { display: 'flex', gap: tokens.spacingHorizontalS, flexWrap: 'wrap', marginBlockEnd: tokens.spacingVerticalL },
  facts: { display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(220px, 1fr))', gap: tokens.spacingVerticalM, margin: 0, marginBlockEnd: tokens.spacingVerticalL },
  fact: { display: 'grid', gap: tokens.spacingVerticalXXS },
  term: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  value: { margin: 0, overflowWrap: 'anywhere' },
  section: { margin: 0, marginBlockEnd: tokens.spacingVerticalS },
});

/** Every query of the accounts, for one invalidation after a change. */
const accountsKey = key(outsideWorkspace, 'members', 'accounts');
const pageSize = 50;
const states = ['active', 'disabled', 'deleted'] as const;
const filters = ['q', 'state'] as const;
const methodTexts = { totp: 'admin.users.method.totp', passkey: 'admin.users.method.passkey', recovery: 'admin.users.method.recovery' } as const;

type Act = 'disable' | 'enable' | 'resetMfa' | 'endSessions' | 'makeOperator' | 'removeOperator' | 'delete';
type Asked = Exclude<Act, 'enable'>;

async function change(act: Act, user: string): Promise<void> {
  const path = { params: { path: { user } } };
  switch (act) {
    case 'disable': await api.POST('/api/v1/admin/users/{user}:disable', path); break;
    case 'enable': await api.POST('/api/v1/admin/users/{user}:enable', path); break;
    case 'resetMfa': await api.POST('/api/v1/admin/users/{user}:reset-mfa', path); break;
    case 'endSessions': await api.POST('/api/v1/admin/users/{user}:end-sessions', path); break;
    case 'makeOperator': await api.PUT('/api/v1/admin/users/{user}/operator', path); break;
    case 'removeOperator': await api.DELETE('/api/v1/admin/users/{user}/operator', path); break;
    default: await api.DELETE('/api/v1/admin/users/{user}', path);
  }
}

/**
 * What an operator may do to an account, as a row's menu and as the buttons of its page, with the dialogs that ask first. Nothing is
 * offered for a deleted account; on the operator's own, only ending its sessions.
 */
function useAccountActions(onDeleted?: () => void): { actionsFor: (user: AdminUser) => MenuAction[]; dialogs: ReactNode } {
  const { t } = useTranslation();
  const client = useQueryClient();
  const notify = useNotify();
  const me = useSignedIn().id;
  const [asking, setAsking] = useState<{ act: Asked; user: AdminUser } | null>(null);
  // Why a deletion was refused for an account that alone owns a workspace: the server's sentence, which names the workspaces.
  const [refusal, setRefusal] = useState<string | null>(null);
  // The dialog closes itself once its action returns; a deletion refused that way keeps it open, with the refusal in it.
  const keepOpen = useRef(false);

  const run = async (act: Act, user: AdminUser) => {
    await change(act, user.id);
    await client.invalidateQueries({ queryKey: accountsKey });
    notify.success(t(`admin.users.done.${act}`, { name: user.name }));
    if (act === 'delete') onDeleted?.();
  };
  const close = () => { setAsking(null); setRefusal(null); };

  const actionsFor = (user: AdminUser): MenuAction[] => {
    if (user.state === 'deleted') return [];
    const ask = (act: Asked) => () => setAsking({ act, user });
    const endSessions: MenuAction = { id: 'endSessions', label: t('admin.users.action.endSessions'), icon: <SignOutRegular />, onSelect: ask('endSessions') };
    if (user.id === me) return [endSessions];
    return [
      user.state === 'disabled'
        ? { id: 'enable', label: t('admin.users.action.enable'), icon: <PersonAvailableRegular />, onSelect: () => { run('enable', user).catch((e: unknown) => notify.error(e)); } }
        : { id: 'disable', label: t('admin.users.action.disable'), icon: <PersonProhibitedRegular />, onSelect: ask('disable') },
      ...(user.secondFactors.length > 0 ? [{ id: 'resetMfa', label: t('admin.users.action.resetMfa'), icon: <KeyResetRegular />, onSelect: ask('resetMfa') }] : []),
      ...(user.state === 'active' ? [endSessions] : []),
      user.isOperator
        ? { id: 'removeOperator', label: t('admin.users.action.removeOperator'), icon: <ShieldDismissRegular />, onSelect: ask('removeOperator') }
        : { id: 'makeOperator', label: t('admin.users.action.makeOperator'), icon: <ShieldAddRegular />, onSelect: ask('makeOperator') },
      { id: 'delete', label: t('admin.users.action.delete'), icon: <DeleteRegular />, danger: true, onSelect: ask('delete') },
    ];
  };

  const user = asking?.user;
  const name = user?.name ?? '';
  const confirming = asking !== null && asking.act !== 'delete' ? asking.act : null;
  const dialogs = (
    <>
      <ConfirmDialog open={confirming !== null} title={confirming ? t(`admin.users.ask.${confirming}`, { name }) : ''}
        confirmLabel={confirming ? t(`admin.users.action.${confirming}`) : ''} danger={confirming !== 'makeOperator'} onClose={close}
        onConfirm={() => run(asking!.act, asking!.user)}>
        <Text>{confirming ? t(`admin.users.body.${confirming === 'endSessions' && user?.id === me ? 'endOwnSessions' : confirming}`, { name }) : ''}</Text>
        {confirming === 'disable' && user?.provisioned === true && <Text>{t('admin.users.provisionedHint')}</Text>}
      </ConfirmDialog>
      <TypeToConfirmDialog open={asking?.act === 'delete'} expected={user?.email ?? ''} title={t('admin.users.ask.delete', { name })} confirmLabel={t('admin.users.action.delete')}
        onClose={() => {
          if (keepOpen.current) keepOpen.current = false;
          else close();
        }}
        onConfirm={async () => {
          setRefusal(null);
          try {
            await run('delete', asking!.user);
          } catch (e) {
            if (!isApiError(e, 'studio.account.owns_workspaces')) throw e;
            keepOpen.current = true;
            setRefusal(e.problem.detail ?? t('admin.users.ownsWorkspacesBody'));
          }
        }}>
        <Text>{t('admin.users.body.delete', { name })}</Text>
        {user?.provisioned === true && <Text>{t('admin.users.provisionedHint')}</Text>}
        {refusal !== null && (
          <MessageBar intent="warning" role="alert">
            <MessageBarBody><MessageBarTitle>{t('admin.users.ownsWorkspaces')}</MessageBarTitle>{refusal}</MessageBarBody>
          </MessageBar>
        )}
      </TypeToConfirmDialog>
    </>
  );
  return { actionsFor, dialogs };
}

function StateBadge({ state }: { state: AdminUser['state'] }) {
  const { t } = useTranslation();
  return state === 'deleted' ? <StatusBadge status="cancelled" label={t('admin.users.deleted')} /> : <StatusBadge status={state} />;
}

function useSecondFactors(): (user: AdminUser) => string {
  const { t } = useTranslation();
  return (user) => (user.secondFactors.length === 0
    ? t('admin.users.none')
    : user.secondFactors.map((m) => (m in methodTexts ? t(methodTexts[m as keyof typeof methodTexts]) : m)).join(', '));
}

function LastSignIn({ user }: { user: AdminUser }) {
  const { t } = useTranslation();
  return user.lastSignInAt === null ? <>{t('admin.users.never')}</> : <span title={formatDateTime(user.lastSignInAt)}>{formatRelative(user.lastSignInAt)}</span>;
}

/** Operator, Provisioned and You: what an account is, beside its name. */
function Marks({ user, operator = true }: { user: AdminUser; operator?: boolean }) {
  const { t } = useTranslation();
  const me = useSignedIn().id;
  return (
    <>
      {user.id === me && <Badge appearance="outline" color="informative">{t('admin.users.you')}</Badge>}
      {operator && user.isOperator && <Badge appearance="tint" color="brand">{t('admin.users.operator')}</Badge>}
      {user.provisioned && <Badge appearance="outline" color="informative">{t('admin.users.provisioned')}</Badge>}
    </>
  );
}

export function AdminUsers() {
  const { t } = useTranslation();
  const styles = useStyles();
  const [search, setSearch] = useUrlState('q');
  const [state, setState] = useUrlState('state');
  const clearFilters = useClearUrlState(filters);
  // The search field keeps what was typed. Clearing from the table's "nothing matches" empties it by mounting it anew, once the address
  // holds no search: mounted sooner, it would take the old search from the address and ask for it again.
  const [bar, setBar] = useState({ mounted: 0, clearing: false });
  if (bar.clearing && search === '') setBar({ mounted: bar.mounted + 1, clearing: false });
  const chosen = states.find((s) => s === state) ?? '';
  const sought = search.trim();
  const accounts = useInfiniteQuery({
    queryKey: [...accountsKey, 'list', sought, chosen],
    initialPageParam: undefined as string | undefined,
    queryFn: async ({ signal, pageParam }) => {
      const page = (await api.GET('/api/v1/admin/users', {
        signal, params: { query: { limit: pageSize, ...(sought ? { search: sought } : {}), ...(chosen ? { state: chosen } : {}), ...(pageParam ? { cursor: pageParam } : {}) } },
      })).data!;
      return { items: page.items.map(asAdminUser), next: page.nextCursor ?? undefined, total: page.total === null || page.total === undefined ? undefined : Number(page.total) };
    },
    getNextPageParam: (last) => last.next,
  });
  const { actionsFor, dialogs } = useAccountActions();
  const secondFactors = useSecondFactors();
  const rows = accounts.data?.pages.flatMap((p) => p.items);
  const total = accounts.data?.pages[accounts.data.pages.length - 1]?.total;
  const stateText = { active: t('status.active'), disabled: t('status.disabled'), deleted: t('admin.users.deleted') };

  // In the server's order, by name: the list is paged, so sorting the rows that have arrived would not sort the list.
  const columns: DataColumn<AdminUser>[] = [
    {
      id: 'name', header: t('admin.users.name'), minWidth: 220,
      cell: (u) => <span className={styles.name}><RouterLink to={`/admin/users/${u.id}`}><Text weight="semibold">{u.name}</Text></RouterLink><Marks user={u} operator={false} /></span>,
    },
    {
      id: 'email', header: t('admin.users.email'), minWidth: 200,
      cell: (u) => <><span className={styles.address}>{u.email}</span>{!u.emailConfirmed && <Caption1 block className={styles.muted}>{t('admin.users.unconfirmed')}</Caption1>}</>,
    },
    { id: 'state', header: t('admin.users.state'), width: 130, cell: (u) => <StateBadge state={u.state} /> },
    { id: 'operator', header: t('admin.users.operator'), width: 120, cell: (u) => (u.isOperator ? <Badge appearance="tint" color="brand">{t('admin.users.operator')}</Badge> : '—') },
    { id: 'secondFactor', header: t('admin.users.secondFactor'), cell: secondFactors },
    { id: 'lastSignIn', header: t('admin.users.lastSignIn'), cell: (u) => <LastSignIn user={u} /> },
    { id: 'workspaces', header: t('admin.users.workspaces'), align: 'end', width: 120, cell: (u) => formatNumber(u.workspaces.length) },
  ];

  return (
    <div>
      <Text className={styles.intro}>{t('admin.users.intro')}</Text>
      <div className={styles.bar}>
        <FilterBar key={bar.mounted} search={search} onSearch={setSearch} searchLabel={t('admin.users.search')} onClear={clearFilters}
          filters={[{
            id: 'state', label: t('admin.users.state'), options: states.map((s) => ({ value: s, label: stateText[s] })), selected: chosen ? [chosen] : [],
            // One state at a time, as the server takes it: choosing another replaces the one chosen.
            onChange: (values) => setState(values.find((v) => v !== chosen) ?? ''),
          }]} />
        {total !== undefined && <Caption1 className={styles.muted} role="status">{t('admin.users.count', { count: total })}</Caption1>}
      </div>
      <DataTable label={t('admin.users.title')} columns={columns} rows={rows} getRowId={(u) => u.id} isLoading={accounts.isPending} error={accounts.error ?? undefined}
        onRetry={() => void accounts.refetch()} rowActions={actionsFor} rowLabel={(u) => u.name}
        filtered={sought !== '' || chosen !== ''} onClearFilters={() => { clearFilters(); setBar((b) => ({ ...b, clearing: true })); }}
        hasMore={accounts.hasNextPage} onLoadMore={() => { if (!accounts.isFetchingNextPage) void accounts.fetchNextPage(); }}
        empty={<EmptyState icon={PeopleRegular} title={t('admin.none')} compact />} />
      {dialogs}
    </div>
  );
}

export function AdminUserPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const { user: id = '' } = useParams();
  const me = useSignedIn();
  const account = useQuery({
    queryKey: [...accountsKey, 'one', id],
    queryFn: async ({ signal }) => asAdminUser((await api.GET('/api/v1/admin/users/{user}', { signal, params: { path: { user: id } } })).data!),
  });
  const { actionsFor, dialogs } = useAccountActions(() => void navigate('/admin/users'));
  const secondFactors = useSecondFactors();
  const back = <RouterLink to="/admin/users" className={styles.back}><ArrowLeftRegular aria-hidden />{t('admin.users.back')}</RouterLink>;
  if (account.error) return <div>{back}<ErrorState error={account.error} onRetry={() => void account.refetch()} /></div>;
  if (!account.data) return <SkeletonBlock lines={6} label={t('app.loading')} />;
  const user = account.data;
  const actions = actionsFor(user);
  const workspaces: DataColumn<AdminUser['workspaces'][number]>[] = [
    {
      // A workspace opens for its members only: it links to its Members settings when the operator is one.
      id: 'workspace', header: t('admin.users.workspace'), sortValue: (w) => w.name,
      cell: (w) => (me.workspaces.some((mine) => mine.slug === w.slug) ? <RouterLink to={`/w/${w.slug}/settings/members`}>{w.name}</RouterLink> : w.name),
    },
    { id: 'role', header: t('admin.users.role'), sortValue: (w) => w.role, cell: (w) => { const known = roleTextKey(w.role); return known ? t(known) : w.role; } },
  ];
  return (
    <div>
      {back}
      <div className={styles.head}>
        <Subtitle1 as="h2" className={styles.title}>{user.name}</Subtitle1>
        <StateBadge state={user.state} />
        <Marks user={user} />
      </div>
      {user.state === 'deleted' && <Text className={styles.hint}>{t('admin.users.deletedHint')}</Text>}
      {user.state !== 'deleted' && user.provisioned && <Text className={styles.hint}>{t('admin.users.provisionedHint')}</Text>}
      {user.state !== 'deleted' && user.id === me.id && <Text className={styles.hint}>{t('admin.users.ownHint')}</Text>}
      {actions.length > 0 && (
        <div className={styles.actions} role="group" aria-label={t('table.rowActions', { name: user.name })}>
          {actions.map((a) => <Button key={a.id} icon={(a.icon as ReactElement | undefined) ?? null} onClick={a.onSelect} data-danger={a.danger || undefined}>{a.label}</Button>)}
        </div>
      )}
      <dl className={styles.facts}>
        <div className={styles.fact}>
          <dt className={styles.term}>{t('admin.users.email')}</dt>
          <dd className={styles.value}>{user.email}{!user.emailConfirmed && <Caption1 block className={styles.muted}>{t('admin.users.unconfirmed')}</Caption1>}</dd>
        </div>
        <div className={styles.fact}><dt className={styles.term}>{t('admin.users.secondFactor')}</dt><dd className={styles.value}>{secondFactors(user)}</dd></div>
        <div className={styles.fact}><dt className={styles.term}>{t('admin.users.lastSignIn')}</dt><dd className={styles.value}><LastSignIn user={user} /></dd></div>
        <div className={styles.fact}><dt className={styles.term}>{t('admin.users.sessions')}</dt><dd className={styles.value}>{formatNumber(user.sessions)}</dd></div>
        <div className={styles.fact}><dt className={styles.term}>{t('admin.users.created')}</dt><dd className={styles.value}>{formatDateTime(user.createdAt)}</dd></div>
      </dl>
      <Subtitle2 as="h3" block className={styles.section}>{t('admin.users.workspaces')}</Subtitle2>
      <DataTable label={t('admin.users.workspacesOf', { name: user.name })} columns={workspaces} rows={user.workspaces} getRowId={(w) => w.slug}
        defaultSort={{ column: 'workspace', direction: 'ascending' }} empty={<EmptyState title={t('admin.users.noWorkspaces')} compact />} />
      {dialogs}
    </div>
  );
}
