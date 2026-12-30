// Confirmations and one-time values (design 12, section 5.4). A dialog confirms only what cannot be undone or what costs, and names what will
// be lost; deleting something large asks for its name; a new key is shown once, and its dialog closes only when the person says they have
// copied it. A modal dialog traps focus and gives it back to what opened it (section 9).
import {
  Button, Checkbox, Dialog, DialogActions, DialogBody, DialogContent, DialogSurface, DialogTitle, Field, Input, makeStyles, Text, tokens,
} from '@fluentui/react-components';
import { ArrowDownloadRegular, CopyRegular } from '@fluentui/react-icons';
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

// Tracked from the start: a dialog that mounts only when it opens must still know what had focus before it.
if (typeof document !== 'undefined') track();

const dialogSelector = '[role="dialog"],[role="alertdialog"]';

function insideAnotherDialog(element: Element | null): boolean {
  return element !== null && element !== document.body && element.closest(dialogSelector) !== null;
}

/**
 * The focus of a modal dialog (design 12, section 9): while it is open, focus stays inside it, even when what opened it (a closing menu,
 * another dialog) hands focus back to its own opener a moment later; when it closes, focus returns to what opened it, unless it has
 * already moved into another dialog. Fluent's focus manager hides from screen readers a modal that focus has left, so this matters.
 */
export function useDialogFocus(open: boolean): (surface: HTMLElement | null) => void {
  track();
  const opener = useRef<HTMLElement | null>(null);
  const surface = useRef<HTMLElement | null>(null);
  useEffect(() => {
    if (!open) return undefined;
    opener.current = lastOutside;
    const pullBack = () => {
      const box = surface.current;
      if (!box || box.contains(document.activeElement)) return;
      if (insideAnotherDialog(document.activeElement) && !box.contains(document.activeElement)) return;
      const first = box.querySelector<HTMLElement>('input:not([disabled]),select:not([disabled]),textarea:not([disabled]),button:not([disabled]),[href],[tabindex]:not([tabindex="-1"])');
      (first ?? box).focus();
    };
    const timers = [setTimeout(pullBack, 0), setTimeout(pullBack, 50), setTimeout(pullBack, 150)];
    const onFocusIn = (e: FocusEvent) => {
      const box = surface.current;
      // Only focus that lands in the page behind is pulled back; a menu or list the dialog opens lives in a portal of its own.
      const target = e.target instanceof Element ? e.target : null;
      if (box && target && !box.contains(target) && !insideAnotherDialog(target) && target.closest('[data-portal-node]') === null) setTimeout(pullBack, 0);
    };
    document.addEventListener('focusin', onFocusIn);
    // An open modal is never hidden from assistive technology. Fluent's focus manager can leave a stale aria-hidden on a dialog opened while
    // a menu or another dialog still held it; the attribute is taken off the dialog and its containers whenever it appears.
    const unhide = () => {
      for (let element: Element | null = surface.current; element && element !== document.body; element = element.parentElement) {
        if (element.getAttribute('aria-hidden') === 'true') element.removeAttribute('aria-hidden');
      }
    };
    const observer = new MutationObserver(unhide);
    observer.observe(document.body, { attributes: true, attributeFilter: ['aria-hidden'], subtree: true });
    timers.push(setTimeout(unhide, 0));
    return () => {
      timers.forEach(clearTimeout);
      observer.disconnect();
      document.removeEventListener('focusin', onFocusIn);
      const element = opener.current;
      setTimeout(() => {
        if (insideAnotherDialog(document.activeElement)) return;
        if (element?.isConnected) element.focus();
      }, 0);
    };
  }, [open]);
  return (element) => { surface.current = element; };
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
  const focusRef = useDialogFocus(open);
  return (
    <Dialog open={open} onOpenChange={(_, d) => { if (!d.open && !busy) onClose(); }} modalType="alert">
      <DialogSurface ref={focusRef}>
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
  const focusRef = useDialogFocus(open);
  const close = () => {
    setTyped('');
    onClose();
  };
  return (
    <Dialog open={open} onOpenChange={(_, d) => { if (!d.open && !busy) close(); }} modalType="alert">
      <DialogSurface ref={focusRef}>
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
  /** Offers Download beside Copy: the file's name and its text (recovery codes one to a line, say). */
  download?: { fileName: string; text: string };
  /** What goes with the value and is as hard to find again: the address to give with it, the snippet that carries it. */
  children?: ReactNode;
}

/** Saves a text as a file of the browser's downloads. */
function saveText(fileName: string, text: string) {
  if (typeof URL.createObjectURL !== 'function') return;
  const a = document.createElement('a');
  a.href = URL.createObjectURL(new Blob([text], { type: 'text/plain;charset=utf-8' }));
  a.download = fileName;
  a.click();
  URL.revokeObjectURL(a.href);
}

export function OneTimeSecretDialog({ open, title, value, onClose, download, children }: OneTimeSecretDialogProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [copied, setCopied] = useState(false);
  const [acknowledged, setAcknowledged] = useState(false);
  const focusRef = useDialogFocus(open);
  const close = () => {
    setCopied(false);
    setAcknowledged(false);
    onClose();
  };
  return (
    <Dialog open={open} modalType="alert">
      <DialogSurface ref={focusRef}>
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
              {download !== undefined && (
                <Button icon={<ArrowDownloadRegular />} onClick={() => saveText(download.fileName, download.text)}>{t('dialog.secret.download')}</Button>
              )}
            </div>
            {children}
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

export interface FormDialogProps {
  open: boolean;
  title: string;
  children: ReactNode;
  /** A verb ("Turn on"). */
  submitLabel: string;
  submitDisabled?: boolean;
  /** Resolves true (or nothing) to close; false keeps the dialog open, the caller having shown why on its fields. */
  onSubmit: () => Promise<boolean | void>;
  onClose: () => void;
}

/** A short form in a dialog: a code to confirm, a name to give. A refusal the caller does not place on a field shows in words. */
export function FormDialog({ open, title, children, submitLabel, submitDisabled = false, onSubmit, onClose }: FormDialogProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const focusRef = useDialogFocus(open);
  const submit = async () => {
    setBusy(true);
    setError(null);
    try {
      if ((await onSubmit()) !== false) onClose();
    } catch (e) {
      setError(e);
    } finally {
      setBusy(false);
    }
  };
  return (
    <Dialog open={open} onOpenChange={(_, d) => { if (!d.open && !busy) onClose(); }}>
      <DialogSurface ref={focusRef}>
        <form onSubmit={(e) => { e.preventDefault(); void submit(); }} noValidate>
          <DialogBody>
            <DialogTitle>{title}</DialogTitle>
            <DialogContent className={styles.content}>
              {children}
              {error !== null && <ErrorState error={error} compact />}
            </DialogContent>
            <DialogActions>
              <Button onClick={onClose} disabled={busy}>{t('common.cancel')}</Button>
              <Button appearance="primary" type="submit" disabled={busy || submitDisabled}>{submitLabel}</Button>
            </DialogActions>
          </DialogBody>
        </form>
      </DialogSurface>
    </Dialog>
  );
}

export interface WideDialogProps {
  open: boolean;
  title: string;
  children: ReactNode;
  onClose: () => void;
  /** `medium` for a list with a short form (who a thing is shared with); `wide`, the default, for an editor with a pane beside it. */
  size?: 'wide' | 'medium';
}

/** A working dialog (an editor with a pane beside it, a list changed in place): no verb, only Close; what it changes is changed as it is typed. */
export function WideDialog({ open, title, children, onClose, size = 'wide' }: WideDialogProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const focusRef = useDialogFocus(open);
  return (
    <Dialog open={open} onOpenChange={(_, d) => { if (!d.open) onClose(); }}>
      <DialogSurface ref={focusRef} style={size === 'medium' ? { maxWidth: 'min(720px, 96vw)', width: '96vw' } : { maxWidth: 'min(1200px, 96vw)', width: '96vw' }}>
        <DialogBody>
          <DialogTitle>{title}</DialogTitle>
          <DialogContent className={styles.content}>{children}</DialogContent>
          <DialogActions><Button appearance="primary" onClick={onClose}>{t('common.close')}</Button></DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
