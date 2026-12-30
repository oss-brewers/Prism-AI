// A workspace whose policy asks for a second factor (L08, section 4), reached in a session opened without one: every route of the workspace
// answers studio.workspace.second_factor_required. The screen says so and leads to the account, where a second factor is set up; setting one
// up marks this session, so that the workspace opens on the way back. A person who has one already, and whose session was opened without
// it, signs in again. The account's routes are not the workspace's and stay reachable.
import { useQueryClient } from '@tanstack/react-query';
import { ShieldKeyholeRegular } from '@fluentui/react-icons';
import { useEffect } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useLocation, useNavigate } from 'react-router';
import { api } from '@/api/client';
import { useSignedIn } from '@/lib/session';
import { Button } from '@/ui/primitives';
import { EmptyState } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { signInPath } from './guards';

export default function SecondFactorNeeded({ workspace, busy, onRetry }: { workspace: string; busy: boolean; onRetry: () => void }) {
  const { t } = useTranslation();
  const me = useSignedIn();
  const client = useQueryClient();
  const navigate = useNavigate();
  const location = useLocation();
  const notify = useNotify();
  const title = t('secondFactor.title');
  useEffect(() => { document.title = t('page.documentTitle', { title }); }, [t, title]);
  const signInAgain = async () => {
    try {
      await api.POST('/api/v1/auth/sign-out');
      client.clear();
      void navigate(signInPath(location));
    } catch (error) {
      notify.error(error);
    }
  };
  return (
    <main>
      <EmptyState icon={ShieldKeyholeRegular} title={title} body={t(me.mfa.enrolled ? 'secondFactor.bodyEnrolled' : 'secondFactor.body', { name: workspace })}
        action={(
          <>
            {me.mfa.enrolled
              ? <Button appearance="primary" onClick={() => void signInAgain()}>{t('secondFactor.signInAgain')}</Button>
              : (
                <Button as="a" href="/me" appearance="primary" onClick={(e) => { if (!e.ctrlKey && !e.metaKey) { e.preventDefault(); void navigate('/me'); } }}>
                  {t('secondFactor.setUp')}
                </Button>
              )}
            <Button disabledFocusable={busy} onClick={onRetry}>{t('common.retry')}</Button>
            <Link to="/workspaces">{t('guard.chooseWorkspace')}</Link>
          </>
        )} />
    </main>
  );
}
