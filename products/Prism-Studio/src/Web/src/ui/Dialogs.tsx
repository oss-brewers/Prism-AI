// Confirmations and one-time values (design 12, section 5.4). A dialog confirms only what cannot be undone or what costs, and names what will
// be lost; deleting something large asks for its name; a new key is shown once, and its dialog closes only when the person says they have
// copied it. A modal dialog traps focus and gives it back to what opened it (section 9).
import {
  Button, Checkbox, Dialog, DialogActions, DialogBody, DialogContent, DialogSurface, DialogTitle, Field, Input, makeStyles, Text, tokens,
} from '@fluentui/react-components';
import { CopyRegular } from '@fluentui/react-icons';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { ErrorState } from './States';

const useStyles = makeStyles({
  content: { display: 'grid', gap: tokens.spacingVerticalM },
  secret: { fontFamily: tokens.fontFamilyMonospace },
  secretRow: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end' },
  grow: { flexGrow: 1 },
});

// The last element that had focus outside any dialog. A dialog's own focus moves before its opener's effects run, so the opener is taken
// from here rather than from document.activeElement when the dialog opens.
let lastOutside: HTMLElement | null = null;
let tracking = false;
function track() {
  if (tracking) return;
  tracking = true;
  document.addEventListener('focusin', (e) => {
    const target = e.target;
    if (target instanceof HTMLElement && !target.closest('[role="dialog"],[role="alertdialog"]')) lastOutside = target;
  }, true);
}

/** Gives focus back to what opened the dialog when it closes (design 12, section 9). */
export function useReturnFocus(open: boolean): void {
  track();
  const opener = useRef<HTMLElement | null>(null);
  useEffect(() => {
    if (!open) return undefined;
    opener.current = lastOutside;
    return () => {
      const element = opener.current;
      setTimeout(() => { if (element?.isConnected) element.focus(); }, 0);
    };
  }, [open]);
}

export interface ConfirmDialogProps {
  open: boolean;
  title: string;
  /** What will happen and what will be lost. */
  children: ReactNode;
  /** A verb that says what the button does ("Revoke key"), never "OK". */
  confirmLabel: string;
  danger?: boolean;
  onConfirm: () => Promise<unknown> | unknown;
  onClose: () => void;
}

function useConfirm(onConfirm: () => Promise<unknown> | unknown, onClose: () => void) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const run = async () => {
    setBusy(true);
    setError(null);
    try {
      await onConfirm();
      onClose();
    } catch (e) {
      setError(e);
    } finally {
      setBusy(false);
    }
  };
  return { busy, error, run };
}

export function ConfirmDialog({ open, title, children, confirmLabel, danger = false, onConfirm, onClose }: ConfirmDialogProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const { busy, error, run } = useConfirm(onConfirm, onClose);
  useReturnFocus(open);
  return (
    <Dialog open={open} onOpenChange={(_, d) => { if (!d.open && !busy) onClose(); }} modalType="alert">
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{title}</DialogTitle>
          <DialogContent className={styles.content}>
            {children}
            {error !== null && <ErrorState error={error} compact />}
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose} disabled={busy}>{t('common.cancel')}</Button>
            <Button appearance="primary" onClick={() => void run()} disabled={busy} data-danger={danger || undefined}>{confirmLabel}</Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

export interface TypeToConfirmDialogProps extends ConfirmDialogProps {
  /** The name the person types to confirm. */
  expected: string;
}

export function TypeToConfirmDialog({ expected, open, title, children, confirmLabel, onConfirm, onClose }: TypeToConfirmDialogProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [typed, setTyped] = useState('');
  const { busy, error, run } = useConfirm(onConfirm, onClose);
  useReturnFocus(open);
  const close = () => {
    setTyped('');
    onClose();
  };
  return (
    <Dialog open={open} onOpenChange={(_, d) => { if (!d.open && !busy) close(); }} modalType="alert">
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{title}</DialogTitle>
          <DialogContent className={styles.content}>
            {children}
            <Field label={t('dialog.typeToConfirm', { name: expected })}>
              <Input value={typed} onChange={(_, d) => setTyped(d.value)} autoComplete="off" spellCheck={false} />
            </Field>
            {error !== null && <ErrorState error={error} compact />}
          </DialogContent>
          <DialogActions>
            <Button onClick={close} disabled={busy}>{t('common.cancel')}</Button>
            <Button appearance="primary" onClick={() => void run()} disabled={busy || typed !== expected} data-danger>{confirmLabel}</Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

export interface OneTimeSecretDialogProps {
  open: boolean;
  title: string;
  /** The value, shown once. It lives in this dialog's props alone; the caller drops it on close. */
  value: string;
  onClose: () => void;
}

export function OneTimeSecretDialog({ open, title, value, onClose }: OneTimeSecretDialogProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [copied, setCopied] = useState(false);
  const [acknowledged, setAcknowledged] = useState(false);
  useReturnFocus(open);
  const close = () => {
    setCopied(false);
    setAcknowledged(false);
    onClose();
  };
  return (
    <Dialog open={open} modalType="alert">
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{title}</DialogTitle>
          <DialogContent className={styles.content}>
            <Text weight="semibold">{t('dialog.secret.once')}</Text>
            <div className={styles.secretRow}>
              <Field label={t('dialog.secret.value')} className={styles.grow}>
                <Input value={value} readOnly className={styles.secret} onFocus={(e) => e.currentTarget.select()} />
              </Field>
              <Button icon={<CopyRegular />} onClick={() => {
                void navigator.clipboard?.writeText(value).then(() => setCopied(true), () => setCopied(false));
              }}>
                {copied ? t('common.copied') : t('common.copy')}
              </Button>
            </div>
            <Checkbox checked={acknowledged} onChange={(_, d) => setAcknowledged(d.checked === true)} label={t('dialog.secret.acknowledge')} />
          </DialogContent>
          <DialogActions>
            <Button appearance="primary" disabled={!acknowledged} onClick={close}>{t('common.close')}</Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
