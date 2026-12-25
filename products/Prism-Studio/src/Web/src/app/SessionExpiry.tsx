// The session's time limit (design 12, section 9, "Time limits"): two minutes before the session would end for want of use, a banner says so
// with "Stay signed in", which reads the person again and so moves the idle expiry (L08, section 1.1).
import { lazy, Suspense, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '@/ui/primitives';
import { useMe } from './session';

export const warnBeforeMs = 2 * 60_000;

const Banner = lazy(() => import('@/ui/Banner'));

export function SessionExpiry() {
  const { t } = useTranslation();
  const me = useMe();
  const idle = me.data?.session?.idleExpiresAt;
  const [due, setDue] = useState<string | null>(null);
  useEffect(() => {
    if (idle === undefined) return undefined;
    const wait = Date.parse(idle) - warnBeforeMs - Date.now();
    const timer = setTimeout(() => setDue(idle), Math.max(0, wait));
    return () => clearTimeout(timer);
  }, [idle]);
  if (due === null || due !== idle) return null;
  return (
    <Suspense fallback={null}>
      <Banner intent="warning" title={t('session.ending')} body={t('session.endingBody')} />
      <Button appearance="primary" onClick={() => void me.refetch()}>{t('session.stay')}</Button>
    </Suspense>
  );
}
