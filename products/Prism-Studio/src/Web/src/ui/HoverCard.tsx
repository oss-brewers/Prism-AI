// A summary of a reference (a person, an app, a version, a run) on hover or focus after 500 ms (design 12, section 5.8). The card adds to what
// the reference says; it never holds the only path to anything, and a click on the reference does what the reference does.
import { makeStyles, Popover, PopoverSurface, tokens } from '@fluentui/react-components';
import { useEffect, useRef, useState, type ReactNode } from 'react';

export const hoverDelayMs = 500;

const useStyles = makeStyles({
  anchor: { display: 'inline-block' },
  surface: { maxWidth: '360px', display: 'grid', gap: tokens.spacingVerticalS },
});

export function HoverCard({ children, content }: { children: ReactNode; content: () => ReactNode }) {
  const styles = useStyles();
  const [open, setOpen] = useState(false);
  const [anchor, setAnchor] = useState<HTMLSpanElement | null>(null);
  const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  useEffect(() => () => clearTimeout(timer.current), []);
  function later(next: boolean, ms: number) {
    clearTimeout(timer.current);
    timer.current = setTimeout(() => setOpen(next), ms);
  }
  return (
    <>
      <span ref={setAnchor} className={styles.anchor}
        onPointerEnter={() => later(true, hoverDelayMs)} onPointerLeave={() => later(false, 200)}
        onFocus={() => later(true, hoverDelayMs)} onBlur={() => later(false, 0)}>
        {children}
      </span>
      {anchor !== null && (
        <Popover open={open} onOpenChange={(_, d) => { if (!d.open) setOpen(false); }} withArrow positioning={{ target: anchor, position: 'below', align: 'start' }}>
          <PopoverSurface className={styles.surface} onPointerEnter={() => clearTimeout(timer.current)} onPointerLeave={() => later(false, 200)}>
            {open && content()}
          </PopoverSurface>
        </Popover>
      )}
    </>
  );
}
