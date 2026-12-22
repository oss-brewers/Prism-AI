import { Field, Textarea, makeStyles, tokens } from '@fluentui/react-components';
import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';

import { useCanvasStoreApi } from './canvasStore';
import { filterVariables, insertReference, triggerAt, variablesFor, type VariableOption } from './variables';

const useStyles = makeStyles({
  field: { position: 'relative' },
  list: {
    position: 'absolute',
    zIndex: 10,
    left: 0,
    right: 0,
    maxHeight: '240px',
    overflowY: 'auto',
    margin: 0,
    padding: tokens.spacingVerticalXXS,
    listStyle: 'none',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke1}`,
    borderRadius: tokens.borderRadiusMedium,
    boxShadow: tokens.shadow16,
  },
  option: {
    display: 'flex',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalM,
    padding: `${tokens.spacingVerticalXXS} ${tokens.spacingHorizontalS}`,
    cursor: 'pointer',
    borderRadius: tokens.borderRadiusSmall,
  },
  active: { backgroundColor: tokens.colorNeutralBackground1Selected },
  type: { color: tokens.colorNeutralForeground3 },
});

interface VariablePickerProps {
  readonly label: string;
  /** The node whose field this is: what it may reference depends on where it is. */
  readonly nodeId: string;
  readonly value: string;
  /** The type the field takes, so that only values of that type are offered. */
  readonly fieldType?: string;
  /** Called with the text when the field loses focus, if it changed. */
  readonly onCommit: (value: string) => void;
}

/**
 * A text field of a node's configuration with the variable picker (design 08, section 4.3): typing `{{`, or `/` at the
 * start of a word, lists what the node may reference — system, conversation and environment variables, its
 * containers' variables and the outputs of the nodes upstream of it — of a type the field accepts. Choosing one puts a
 * well-formed reference in place of what was typed.
 */
export function VariablePicker({ label, nodeId, value, fieldType, onCommit }: VariablePickerProps) {
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const store = useCanvasStoreApi();
  const listId = useId();
  const input = useRef<HTMLTextAreaElement>(null);
  const [text, setText] = useState(value);
  const [trigger, setTrigger] = useState<{ start: number; query: string } | undefined>();
  const [options, setOptions] = useState<readonly VariableOption[]>([]);
  const [active, setActive] = useState(0);
  const [caret, setCaret] = useState<number | undefined>();

  useEffect(() => {
    setText(value);
  }, [value]);

  useEffect(() => {
    if (caret !== undefined && input.current) {
      input.current.setSelectionRange(caret, caret);
      setCaret(undefined);
    }
  }, [caret]);

  const update = (next: string, position: number) => {
    setText(next);
    const found = triggerAt(next, position);
    setTrigger(found);
    if (found) {
      const { nodes, edges, catalogue, variables } = store.getState();
      setOptions(filterVariables(variablesFor(nodes, edges, catalogue, variables, nodeId), found.query, fieldType));
      setActive(0);
    }
  };

  const choose = (option: VariableOption) => {
    if (!trigger) {
      return;
    }

    const position = input.current?.selectionStart ?? text.length;
    const inserted = insertReference(text, trigger, position, option.reference);
    setText(inserted.text);
    setTrigger(undefined);
    setCaret(inserted.caret);
    input.current?.focus();
  };

  const open = trigger !== undefined && options.length > 0;
  const onKeyDown = (event: KeyboardEvent<HTMLTextAreaElement>) => {
    if (!open) {
      return;
    }

    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      const delta = event.key === 'ArrowDown' ? 1 : -1;
      setActive((current) => (current + delta + options.length) % options.length);
    } else if (event.key === 'Enter' || event.key === 'Tab') {
      event.preventDefault();
      const option = options[active];
      if (option) {
        choose(option);
      }
    } else if (event.key === 'Escape') {
      event.preventDefault();
      setTrigger(undefined);
    }
  };

  return (
    <div className={styles.field}>
      <Field label={label}>
        <Textarea
          textarea={{ ref: input }}
          value={text}
          resize="vertical"
          role="combobox"
          aria-autocomplete="list"
          aria-expanded={open}
          aria-controls={listId}
          aria-activedescendant={open ? `${listId}-${String(active)}` : undefined}
          onChange={(event, data) => {
            update(data.value, event.target.selectionStart);
          }}
          onKeyDown={onKeyDown}
          onBlur={() => {
            setTrigger(undefined);
            if (text !== value) {
              onCommit(text);
            }
          }}
        />
      </Field>
      {open ? (
        <ul id={listId} role="listbox" aria-label={t('variables.title')} className={styles.list}>
          {options.map((option, index) => (
            <li
              key={option.reference}
              id={`${listId}-${String(index)}`}
              role="option"
              aria-selected={index === active}
              className={index === active ? `${styles.option} ${styles.active}` : styles.option}
              // Chosen on the press, which must not blur the field: the keys of the list are the field's.
              onMouseDown={(event) => {
                event.preventDefault();
                choose(option);
              }}
            >
              <span>{option.reference}</span>
              <span className={styles.type}>
                {option.source ? `${option.source} · ` : ''}
                {option.type}
              </span>
            </li>
          ))}
        </ul>
      ) : null}
    </div>
  );
}
