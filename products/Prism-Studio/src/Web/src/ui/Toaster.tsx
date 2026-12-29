// Toasts (design 12, sections 4.1 and 5.8): the outcome of an action that finished out of sight, bottom right, one at a time with a queue.
// An undoable action is not confirmed: its toast offers Undo for ten seconds instead (P5).
import { Link, Toast, ToastBody, ToastTitle, ToastTrigger, useToastController } from '@fluentui/react-components';
import { lazy, Suspense, useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { describeProblem } from '@/lib/problemMessages';
import { toasterId, whenToasterReady } from './toasterId';

export const undoWindowMs = 10_000;

const ToasterHost = lazy(() => import('./ToasterHost'));

export function StudioToaster() {
  return (
    <Suspense fallback={null}>
      <ToasterHost />
    </Suspense>
  );
}

export interface Notify {
  success(text: string): void;
  info(text: string): void;
  /** The error's sentence (design 12, section 8). */
  error(error: unknown): void;
  /** Done already; Undo reverses it. */
  undoable(text: string, undo: () => void): void;
}

export function useNotify(): Notify {
  const { t } = useTranslation();
  const { dispatchToast, dismissToast } = useToastController(toasterId);
  return useMemo(() => {
    const show = (intent: 'success' | 'info' | 'error', title: string, body?: string) => whenToasterReady(() =>
      dispatchToast(
        <Toast>
          <ToastTitle>{title}</ToastTitle>
          {body !== undefined && <ToastBody>{body}</ToastBody>}
        </Toast>,
        { intent, politeness: intent === 'error' ? 'assertive' : 'polite', timeout: intent === 'error' ? 8000 : 5000 },
      ));
    return {
      success: (text) => show('success', text),
      info: (text) => show('info', text),
      error: (error) => {
        const p = describeProblem(error);
        show('error', p.text === null ? (p.detail ?? t('problem.internal')) : t(p.text, p.values));
      },
      undoable: (text, undo) => {
        const toastId = `undo-${Date.now()}-${Math.random().toString(36).slice(2)}`;
        whenToasterReady(() => dispatchToast(
          <Toast>
            <ToastTitle action={
              <ToastTrigger>
                <Link onClick={() => { undo(); dismissToast(toastId); }}>{t('common.undo')}</Link>
              </ToastTrigger>
            }>
              {text}
            </ToastTitle>
          </Toast>,
          { toastId, intent: 'success', politeness: 'polite', timeout: undoWindowMs },
        ));
      },
    };
  }, [dispatchToast, dismissToast, t]);
}
