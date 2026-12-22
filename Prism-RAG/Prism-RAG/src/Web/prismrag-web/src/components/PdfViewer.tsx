import { Spinner, Text, makeStyles, mergeClasses, tokens } from '@fluentui/react-components';
import { GlobalWorkerOptions, getDocument, type PDFDocumentProxy } from 'pdfjs-dist';
import workerUrl from 'pdfjs-dist/build/pdf.worker.min.mjs?url';
import { forwardRef, useCallback, useEffect, useImperativeHandle, useMemo, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

// The worker is served from the same origin as the application, by the bundler.
GlobalWorkerOptions.workerSrc = workerUrl;

/** A region of a page to mark: a chunk's box in page points from the top left corner (left, top, right, bottom). */
export interface PdfHighlight {
  readonly id: string;
  readonly page: number;
  readonly box: readonly number[];
}

/** What a viewer's owner can ask of it. */
export interface PdfViewerHandle {
  /** Brings a page into view, and the top of a box on it when one is given. */
  scrollTo: (page: number, box?: readonly number[]) => void;
}

/** A box in page points as a rectangle in rendered pixels, at a scale. */
export function scaleBox(box: readonly number[], scale: number) {
  const [left = 0, top = 0, right = 0, bottom = 0] = box;
  return {
    left: left * scale,
    top: top * scale,
    width: Math.max(0, right - left) * scale,
    height: Math.max(0, bottom - top) * scale,
  };
}

/** The highlight under a point of a page in rendered pixels, the smallest when boxes overlap. */
export function hitTest(
  highlights: readonly PdfHighlight[],
  page: number,
  x: number,
  y: number,
  scale: number,
): string | undefined {
  return highlights
    .filter((highlight) => highlight.page === page)
    .map((highlight) => ({ id: highlight.id, rect: scaleBox(highlight.box, scale) }))
    .filter(({ rect }) => x >= rect.left && x <= rect.left + rect.width && y >= rect.top && y <= rect.top + rect.height)
    .sort((a, b) => a.rect.width * a.rect.height - b.rect.width * b.rect.height)[0]?.id;
}

/** The pages to render: those within the viewport and a margin of a viewport above and below. */
export function nearPages(
  offsets: readonly number[],
  heights: readonly number[],
  scrollTop: number,
  viewport: number,
): number[] {
  const from = scrollTop - viewport;
  const to = scrollTop + viewport * 2;
  const near: number[] = [];
  offsets.forEach((offset, page) => {
    if (offset + (heights[page] ?? 0) >= from && offset <= to) near.push(page);
  });
  return near;
}

const gap = 16;

const useStyles = makeStyles({
  viewer: {
    position: 'relative',
    overflowY: 'auto',
    // A height of its own, so that the pages below the fold stay out of the viewport and are not rendered.
    height: '75vh',
    minHeight: '320px',
    backgroundColor: tokens.colorNeutralBackground3,
  },
  page: {
    position: 'absolute',
    left: '50%',
    transform: 'translateX(-50%)',
    backgroundColor: tokens.colorNeutralBackground1,
    boxShadow: tokens.shadow4,
  },
  canvas: { display: 'block', width: '100%', height: '100%' },
  highlight: {
    position: 'absolute',
    border: `1px solid ${tokens.colorPaletteYellowBorderActive}`,
    backgroundColor: 'rgba(255, 214, 0, 0.18)',
    cursor: 'pointer',
    padding: 0,
  },
  selected: {
    backgroundColor: 'rgba(255, 140, 0, 0.35)',
    border: `2px solid ${tokens.colorPaletteDarkOrangeBorderActive}`,
  },
});

interface PdfViewerProps {
  /** The PDF's bytes, read when the viewer opens. */
  readonly load: () => Promise<ArrayBuffer>;
  readonly highlights: readonly PdfHighlight[];
  readonly selected?: string | undefined;
  readonly onSelect?: (id: string) => void;
  readonly scale?: number;
  readonly label: string;
}

/**
 * A PDF (FR-CHK-002, NFR-PERF-022): its pages laid out at once from the first page's size and rendered only when they come
 * near the viewport, so that a long document opens at once; a layer over each rendered page marks the chunks' regions,
 * which select their chunk when clicked; and its owner can bring a page and a box into view.
 */
export const PdfViewer = forwardRef<PdfViewerHandle, PdfViewerProps>(function PdfViewer(
  { load, highlights, selected, onSelect, scale = 1.25, label },
  ref,
) {
  const { t } = useTranslation('common');
  const styles = useStyles();
  const container = useRef<HTMLDivElement>(null);
  const [document, setDocument] = useState<PDFDocumentProxy>();
  const [size, setSize] = useState<{ width: number; height: number }>({ width: 612, height: 792 });
  const [failed, setFailed] = useState<string>();
  const [near, setNear] = useState<number[]>([0, 1]);

  useEffect(() => {
    const state = { cancelled: false };
    let task: ReturnType<typeof getDocument> | undefined;
    void (async () => {
      try {
        const data = await load();
        task = getDocument({ data: new Uint8Array(data) });
        const opened = await task.promise;
        const first = await opened.getPage(1);
        const viewport = first.getViewport({ scale: 1 });
        if (!state.cancelled) {
          setSize({ width: viewport.width, height: viewport.height });
          setDocument(opened);
        }
      } catch (error) {
        if (!state.cancelled) setFailed(error instanceof Error ? error.message : String(error));
      }
    })();
    return () => {
      state.cancelled = true;
      void task?.destroy();
    };
  }, [load]);

  const pages = document?.numPages ?? 0;
  const height = size.height * scale;
  const offsets = useMemo(
    () => Array.from({ length: pages }, (_, page) => gap + page * (height + gap)),
    [pages, height],
  );
  const heights = useMemo(() => offsets.map(() => height), [offsets, height]);

  const update = useCallback(() => {
    const element = container.current;
    if (!element) return;
    setNear(nearPages(offsets, heights, element.scrollTop, element.clientHeight || height));
  }, [offsets, heights, height]);

  useEffect(() => {
    update();
  }, [update]);

  useImperativeHandle(
    ref,
    () => ({
      scrollTo: (page, box) => {
        const element = container.current;
        if (!element || offsets[page] === undefined) return;
        element.scrollTop = Math.max(0, (offsets[page] ?? 0) + (box ? (box[1] ?? 0) * scale : 0) - gap);
        update();
      },
    }),
    [offsets, scale, update],
  );

  if (failed) return <Text role="alert">{t('pdf.failed', { message: failed })}</Text>;
  if (!document) return <Spinner label={t('pdf.loading')} />;

  return (
    <div
      ref={container}
      className={styles.viewer}
      role="document"
      aria-label={label}
      onScroll={update}
      data-pages={pages}
    >
      <div style={{ height: `${String(gap + pages * (height + gap))}px`, position: 'relative' }}>
        {near.map((page) => (
          <PdfPage
            key={page}
            document={document}
            page={page}
            top={offsets[page] ?? 0}
            width={size.width * scale}
            height={height}
            scale={scale}
            highlights={highlights.filter((highlight) => highlight.page === page)}
            selected={selected}
            onSelect={onSelect}
          />
        ))}
      </div>
    </div>
  );
});

interface PdfPageProps {
  readonly document: PDFDocumentProxy;
  readonly page: number;
  readonly top: number;
  readonly width: number;
  readonly height: number;
  readonly scale: number;
  readonly highlights: readonly PdfHighlight[];
  readonly selected: string | undefined;
  readonly onSelect: ((id: string) => void) | undefined;
}

function PdfPage({ document, page, top, width, height, scale, highlights, selected, onSelect }: PdfPageProps) {
  const { t } = useTranslation('common');
  const styles = useStyles();
  const canvas = useRef<HTMLCanvasElement>(null);

  useEffect(() => {
    const state = { cancelled: false };
    let task: { cancel: () => void } | undefined;
    void (async () => {
      const loaded = await document.getPage(page + 1);
      const viewport = loaded.getViewport({ scale });
      const element = canvas.current;
      const context = element?.getContext('2d');
      if (state.cancelled || !element || !context) return;
      element.width = viewport.width;
      element.height = viewport.height;
      const rendering = loaded.render({ canvas: element, canvasContext: context, viewport });
      task = rendering;
      await rendering.promise.catch(() => undefined);
    })();
    return () => {
      state.cancelled = true;
      task?.cancel();
    };
  }, [document, page, scale]);

  return (
    <div
      className={styles.page}
      style={{ top: `${String(top)}px`, width: `${String(width)}px`, height: `${String(height)}px` }}
      data-page={page}
      aria-label={t('pdf.page', { page: page + 1 })}
      role="region"
    >
      <canvas ref={canvas} className={styles.canvas} aria-hidden="true" />
      {highlights.map((highlight) => {
        const rect = scaleBox(highlight.box, scale);
        return (
          <button
            key={`${highlight.id}-${String(rect.top)}`}
            type="button"
            className={mergeClasses(styles.highlight, highlight.id === selected && styles.selected)}
            style={{ left: rect.left, top: rect.top, width: rect.width, height: rect.height }}
            aria-label={t('pdf.region', { page: page + 1 })}
            aria-pressed={highlight.id === selected}
            onClick={() => onSelect?.(highlight.id)}
          />
        );
      })}
    </div>
  );
}
