// Editing a name where it is shown (design 12, section 5.8): click it or press Enter, then Enter saves and Escape cancels. Leaving the field
// saves too, so that nothing typed is lost. The save is the caller's, usually optimistic; a refusal shows its sentence under the field.
import { Button, Input, makeStyles, Text, tokens } from '@fluentui/react-components';
import { EditRegular } from '@fluentui/react-icons';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { describeProblem } from '@/lib/problemMessages';

const useStyles = makeStyles({
  root: { display: 'inline-grid', gap: tokens.spacingVerticalXXS },
  view: { justifyContent: 'flex-start', minWidth: 0, fontWeight: 'inherit', fontSize: 'inherit' },
  error: { color: tokens.colorPaletteRedForeground1 },
});

export interface InlineEditProps {
  value: string;
  /** The accessible name of the field and of the button that opens it ("Name of the solution"). */
  label: string;
  onSave: (value: string) => Promise<unknown> | unknown;
  /** A message for a value that may not be saved, or undefined. */
  validate?: (value: string) => string | undefined;
  disabled?: boolean;
}

export function InlineEdit({ value, label, onSave, validate, disabled = false }: InlineEditProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState(value);
  const [error, setError] = useState<string | null>(null);
  const done = useRef(false);

  const open = () => {
    setDraft(value);
    setError(null);
    done.current = false;
    setEditing(true);
  };
  const cancel = () => {
    done.current = true;
    setEditing(false);
    setError(null);
  };
  const save = async () => {
    if (done.current) return;
    const next = draft.trim();
    if (next === value) {
      cancel();
      return;
    }
    const invalid = validate?.(next);
    if (invalid !== undefined) {
      setError(invalid);
      return;
    }
    done.current = true;
    setEditing(false);
    try {
      await onSave(next);
    } catch (e) {
      const p = describeProblem(e);
      setDraft(next);
      setError(p.text === null ? (p.detail ?? t('problem.internal')) : t(p.text, p.values));
      done.current = false;
      setEditing(true);
    }
  };

  if (!editing) {
    return (
      <Button appearance="transparent" className={styles.view} icon={disabled ? null : <EditRegular />} iconPosition="after"
        onClick={open} disabled={disabled} aria-label={t('inlineEdit.edit', { label, value })}>
        <Text truncate wrap={false}>{value}</Text>
      </Button>
    );
  }
  return (
    <span className={styles.root}>
      <Input
        autoFocus
        value={draft}
        aria-label={label}
        aria-invalid={error !== null}
        onChange={(_, d) => { setDraft(d.value); setError(null); }}
        onKeyDown={(e) => {
          if (e.key === 'Enter') { e.preventDefault(); void save(); }
          if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); cancel(); }
        }}
        onBlur={() => void save()}
      />
      {error !== null && <Text size={200} className={styles.error} role="alert">{error}</Text>}
    </span>
  );
}
