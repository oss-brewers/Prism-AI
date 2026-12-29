// A divider that resizes what is beside it (design 12, section 5.7): drag it; double-click resets; with focus, the arrows resize by 16 px and
// Home and End go to the bounds. A separator with its value, so that a screen reader says the size.
import { makeStyles, mergeClasses, tokens } from '@fluentui/react-components';
import { useRef, type KeyboardEvent, type PointerEvent } from 'react';

const step = 16;

const useStyles = makeStyles({
  handle: {
    flexShrink: 0, width: '8px', cursor: 'col-resize', position: 'relative', touchAction: 'none', outlineStyle: 'none',
    '::after': {
      content: '""', position: 'absolute', insetBlock: 0, insetInlineStart: '3px', width: '2px', backgroundColor: tokens.colorNeutralStroke2,
    },
    ':hover::after': { backgroundColor: tokens.colorBrandStroke1 },
    ':focus-visible::after': { backgroundColor: tokens.colorStrokeFocus2, width: '4px', insetInlineStart: '2px' },
  },
});

export interface ResizeHandleProps {
  /** "Resize the side panel". */
  label: string;
  value: number;
  min: number;
  max: number;
  defaultValue: number;
  onChange: (value: number) => void;
  /** Which way a drag to the right moves: 'grow' when the resized part is to the left of the handle. */
  direction: 'grow' | 'shrink';
  className?: string;
}

export function ResizeHandle({ label, value, min, max, defaultValue, onChange, direction, className }: ResizeHandleProps) {
  const styles = useStyles();
  const start = useRef<{ x: number; value: number } | null>(null);
  const clamp = (v: number) => Math.round(Math.min(max, Math.max(min, v)));
  const sign = direction === 'grow' ? 1 : -1;
  const rtl = () => document.dir === 'rtl';

  const onPointerDown = (e: PointerEvent<HTMLDivElement>) => {
    if (e.button !== 0) return;
    e.stopPropagation();
    e.currentTarget.setPointerCapture?.(e.pointerId);
    start.current = { x: e.clientX, value };
  };
  const onPointerMove = (e: PointerEvent<HTMLDivElement>) => {
    if (start.current === null) return;
    const dx = (e.clientX - start.current.x) * (rtl() ? -1 : 1);
    onChange(clamp(start.current.value + sign * dx));
  };
  const onPointerUp = (e: PointerEvent<HTMLDivElement>) => {
    start.current = null;
    e.currentTarget.releasePointerCapture?.(e.pointerId);
  };
  const onKeyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    const grow = rtl() ? 'ArrowLeft' : 'ArrowRight';
    const shrink = rtl() ? 'ArrowRight' : 'ArrowLeft';
    let next: number | undefined;
    if (e.key === grow) next = value + sign * step;
    else if (e.key === shrink) next = value - sign * step;
    else if (e.key === 'Home') next = min;
    else if (e.key === 'End') next = max;
    else if (e.key === 'Enter') next = defaultValue;
    if (next !== undefined) {
      e.preventDefault();
      e.stopPropagation();
      onChange(clamp(next));
    }
  };

  return (
    <div
      role="separator"
      aria-orientation="vertical"
      aria-label={label}
      aria-valuenow={value}
      aria-valuemin={min}
      aria-valuemax={max}
      tabIndex={0}
      className={mergeClasses(styles.handle, className)}
      onPointerDown={onPointerDown}
      onPointerMove={onPointerMove}
      onPointerUp={onPointerUp}
      onPointerCancel={onPointerUp}
      onDoubleClick={() => onChange(defaultValue)}
      onKeyDown={onKeyDown}
    />
  );
}
