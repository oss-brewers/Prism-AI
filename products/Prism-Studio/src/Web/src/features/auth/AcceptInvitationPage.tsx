// The link of an invitation email: /accept-invitation?token=…. Signed in, the invitation is accepted as the page opens and the person goes
// to the workspace; an invitation sent to another address says so and offers to sign in with that one. Signed out, the page offers sign-in,
// which comes back here, or an account made with the invitation, which registration by invitation only needs.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useSearchParams } from 'react-router';
import { api } from '@/api/client';
import { key, outsideWorkspace } from '@/api/keys';
import type { Me } from '@/api/pending';
import { isApiError } from '@/api/problems';
import { Button, Text } from '@/ui/primitives';
import { ErrorState, SkeletonBlock } from '@/ui/States';
import { AuthFrame, PageLink, useAuthOptions, useAuthStyles, useProblemText } from './AuthFrame';

const meKey = key(outsideWorkspace, 'me');

function signedOut(error: unknown): boolean {
  return isApiError(error, 'studio.auth.required') || isApiError(error, 'studio.auth.mfa_required');
}

export default function AcceptInvitationPage() {
  const { t } = useTranslation();
  const [params] = useSearchParams();
  const token = params.get('token') ?? '';
  const here = `/accept-invitation?token=${encodeURIComponent(token)}`;
  const me = useQuery({
    queryKey: meKey,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/me', { signal })).data as Me,
    staleTime: 5 * 60_000,
  });

  if (token === '') {
    return (
      <AuthFrame title={t('acceptInvitation.title')}>
        <Text role="alert">{t('problem.invitationInvalid')}</Text>
        <PageLink to="/">{t('guard.goHome')}</PageLink>
      </AuthFrame>
    );
  }
  if (me.isPending) {
    return (
      <AuthFrame title={t('acceptInvitation.title')}>
        <SkeletonBlock lines={2} label={t('app.loading')} />
      </AuthFrame>
    );
  }
  if (me.isError && !signedOut(me.error)) {
    return (
      <AuthFrame title={t('acceptInvitation.title')}>
        <ErrorState error={me.error} onRetry={() => void me.refetch()} compact />
      </AuthFrame>
    );
  }
  return me.data ? <Accept token={token} me={me.data} here={here} /> : <SignedOut token={token} here={here} />;
}

/** Signed in: accepted once as the page opens, then on to the workspace. */
function Accept({ token, me, here }: { token: string; me: Me; here: string }) {
  const { t } = useTranslation();
  const styles = useAuthStyles();
  const problemText = useProblemText();
  const navigate = useNavigate();
  const client = useQueryClient();
  const [error, setError] = useState<unknown>(null);
  const started = useRef(false);

  useEffect(() => {
    if (started.current) return;
    started.current = true;
    void (async () => {
      try {
        const workspace = (await api.POST('/api/v1/invitations:accept', { body: { token } })).data!;
        // The new membership is in the person's workspaces before the workspace's guard reads them.
        await client.invalidateQueries({ queryKey: meKey, exact: true });
        await client.invalidateQueries({ queryKey: key(outsideWorkspace, 'workspaces'), exact: true });
        void navigate(`/w/${workspace.slug}`, { replace: true });
      } catch (failure) {
        setError(failure);
      }
    })();
  }, [client, navigate, token]);

  const signOutAndBack = async () => {
    try {
      await api.POST('/api/v1/auth/sign-out');
    } finally {
      client.clear();
      void navigate(`/sign-in?return=${encodeURIComponent(here)}`, { replace: true });
    }
  };

  if (error === null) {
    return (
      <AuthFrame title={t('acceptInvitation.title')}>
        <SkeletonBlock lines={2} label={t('acceptInvitation.accepting')} />
      </AuthFrame>
    );
  }
  const otherAddress = isApiError(error, 'studio.auth.forbidden');
  return (
    <AuthFrame title={t('acceptInvitation.title')}>
      <Text role="alert" className={styles.error}>{otherAddress ? t('acceptInvitation.otherAddress', { email: me.email }) : problemText(error)}</Text>
      {otherAddress && <Button appearance="primary" onClick={() => void signOutAndBack()}>{t('acceptInvitation.switchAccount')}</Button>}
      <PageLink to="/">{t('guard.goHome')}</PageLink>
    </AuthFrame>
  );
}

/** Signed out: sign in and come back, or make an account with the invitation. */
function SignedOut({ token, here }: { token: string; here: string }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const options = useAuthOptions();
  const back = encodeURIComponent(here);
  const canRegister = options.data?.registration !== 'closed';
  return (
    <AuthFrame title={t('acceptInvitation.title')}>
      <Text>{t('acceptInvitation.signedOut')}</Text>
      <Button appearance="primary" onClick={() => void navigate(`/sign-in?return=${back}`)}>{t('acceptInvitation.signIn')}</Button>
      {canRegister && (
        <Text>
          {t('acceptInvitation.noAccount')} <PageLink to={`/sign-up?invitation=${encodeURIComponent(token)}&return=${back}`}>{t('acceptInvitation.createAccount')}</PageLink>
        </Text>
      )}
    </AuthFrame>
  );
}
