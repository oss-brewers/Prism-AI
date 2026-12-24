import { makeStyles } from '@fluentui/react-components';
import { useEffect, useRef, useState, type ReactNode } from 'react';

import { MarkdownView } from './MarkdownView';

/** The least time between two renders of a streaming text (design 08 §4.1). */
export const streamingRenderMs = 50;

const useStyles = makeStyles({
  // Read by assistive technology, not shown.
  live: {
    position: 'absolute',
    width: '1px',
    height: '1px',
    overflow: 'hidden',
    clipPath: 'inset(50%)',
    whiteSpace: 'nowrap',
  },
});

/** The text up to its last complete sentence: what a live region announces while the rest is still arriving. */
export function completeSentences(text: string): string {
  const match = /^[\s\S]*[.!?…:](?=\s|$)/.exec(text);
  return match ? match[0] : '';
}

export interface StreamingTextProps {
  /** The text so far. */
  readonly text: string;
  /** Whether more is coming; once it is not, the whole text shows at once. */
  readonly streaming: boolean;
  /** Renders the text; Markdown by default. */
  readonly render?: (text: string) => ReactNode;
}

/**
 * A text that grows while an answer streams (design 08 §4.1): deltas are kept as they arrive and the view re-renders at
 * most every 50 ms; a polite live region is updated at sentence boundaries, not per token. Once the answer is complete
 * the text is read where it stands.
 */
export function StreamingText({ text, streaming, render }: StreamingTextProps) {
  const styles = useStyles();
  const [shown, setShown] = useState(text);
  const latest = useRef(text);
  const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  latest.current = text;

  useEffect(() => {
    if (!streaming) {
      clearTimeout(timer.current);
      timer.current = undefined;
      setShown(text);
      return;
    }

    // A render is due at most once a period; the deltas that arrive meanwhile are shown together.
    timer.current ??= setTimeout(() => {
      timer.current = undefined;
      setShown(latest.current);
    }, streamingRenderMs);
  }, [text, streaming]);

  useEffect(
    () => () => {
      clearTimeout(timer.current);
    },
    [],
  );

  const announced = completeSentences(shown);
  return (
    <>
      {/* While it streams the text is read through the live region alone, so that it is not read twice. */}
      <div aria-hidden={streaming ? 'true' : undefined}>{render ? render(shown) : <MarkdownView text={shown} />}</div>
      <div className={styles.live} aria-live="polite" aria-atomic="false">
        {streaming ? announced : null}
      </div>
    </>
  );
}
