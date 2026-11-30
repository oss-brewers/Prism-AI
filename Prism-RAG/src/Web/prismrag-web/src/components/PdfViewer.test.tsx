import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createRef } from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { AppProviders } from '@/app/AppProviders';
import { present } from '@/test/present';

import { hitTest, nearPages, PdfViewer, scaleBox, type PdfViewerHandle } from './PdfViewer';

const pages = vi.hoisted(() => ({ count: 500, rendered: [] as number[] }));

// The PDF library is replaced: a document of pages of 600 by 800 points, which records the pages it renders.
vi.mock('pdfjs-dist', () => ({
  GlobalWorkerOptions: {},
  getDocument: () => ({
    promise: Promise.resolve({
      numPages: pages.count,
      getPage: (number: number) =>
        Promise.resolve({
          getViewport: ({ scale }: { scale: number }) => ({ width: 600 * scale, height: 800 * scale }),
          render: () => {
            pages.rendered.push(number);
            return { promise: Promise.resolve(), cancel: () => undefined };
          },
        }),
    }),
    destroy: () => Promise.resolve(),
  }),
}));

beforeEach(() => {
  pages.count = 500;
  pages.rendered = [];
  HTMLCanvasElement.prototype.getContext = vi.fn(() => ({})) as never;
});

const load = () => Promise.resolve(new ArrayBuffer(8));

describe('PdfViewerTests', () => {
  it('scales the boxes of page points to rendered pixels at each zoom', () => {
    expect(scaleBox([10, 20, 110, 70], 1)).toEqual({ left: 10, top: 20, width: 100, height: 50 });
    expect(scaleBox([10, 20, 110, 70], 2)).toEqual({ left: 20, top: 40, width: 200, height: 100 });
    expect(scaleBox([10, 20, 110, 70], 0.5)).toEqual({ left: 5, top: 10, width: 50, height: 25 });
    expect(scaleBox([50, 50, 40, 40], 1)).toEqual({ left: 50, top: 50, width: 0, height: 0 });
  });

  it('reports the chunk of a point inside its box, the smallest when boxes overlap', () => {
    const highlights = [
      { id: 'big', page: 0, box: [0, 0, 300, 300] },
      { id: 'small', page: 0, box: [100, 100, 150, 150] },
      { id: 'other', page: 1, box: [0, 0, 300, 300] },
    ];

    expect(hitTest(highlights, 0, 120 * 2, 120 * 2, 2)).toBe('small');
    expect(hitTest(highlights, 0, 50, 50, 1)).toBe('big');
    expect(hitTest(highlights, 0, 400, 400, 1)).toBeUndefined();
    expect(hitTest(highlights, 1, 10, 10, 1)).toBe('other');
  });

  it('renders only the pages near the viewport of a long document', async () => {
    render(
      <AppProviders>
        <PdfViewer load={load} highlights={[]} label="Report" />
      </AppProviders>,
    );

    const viewer = await screen.findByRole('document', { name: 'Report' });
    expect(viewer).toHaveAttribute('data-pages', '500');
    expect(nearPages([16, 1016, 2016, 3016], [1000, 1000, 1000, 1000], 2000, 1000)).toEqual([0, 1, 2, 3]);
    expect(nearPages([16, 1016, 2016, 3016, 4016, 5016], [1000, 1000, 1000, 1000, 1000, 1000], 0, 600)).toEqual([0, 1]);
    await waitFor(() => {
      expect(pages.rendered.length).toBeGreaterThan(0);
    });
    expect(screen.getAllByRole('region', { name: /^Page / }).length).toBeLessThan(5);
    expect(Math.max(...pages.rendered)).toBeLessThan(5);
  });

  it('marks the chunks of a page, selects the one clicked, and brings a page into view when asked', async () => {
    const onSelect = vi.fn();
    const ref = createRef<PdfViewerHandle>();
    render(
      <AppProviders>
        <PdfViewer
          ref={ref}
          load={load}
          scale={1}
          label="Report"
          selected="c2"
          onSelect={onSelect}
          highlights={[
            { id: 'c1', page: 0, box: [10, 20, 110, 70] },
            { id: 'c2', page: 0, box: [10, 100, 110, 150] },
            { id: 'c9', page: 40, box: [10, 20, 110, 70] },
          ]}
        />
      </AppProviders>,
    );

    const regions = await screen.findAllByRole('button', { name: 'A chunk on page 1' });
    expect(regions).toHaveLength(2);
    expect(regions[0]).toHaveStyle({ left: '10px', top: '20px', width: '100px', height: '50px' });
    expect(regions[1]).toHaveAttribute('aria-pressed', 'true');
    await userEvent.click(present(regions[0]));
    expect(onSelect).toHaveBeenCalledWith('c1');

    const viewer = screen.getByRole('document', { name: 'Report' });
    act(() => {
      ref.current?.scrollTo(40, [10, 20, 110, 70]);
    });
    expect(viewer.scrollTop).toBe(16 + 40 * (800 + 16) + 20 - 16);
    expect(await screen.findByRole('region', { name: 'Page 41' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'A chunk on page 41' })).toBeInTheDocument();
  });

  it('says so when the document cannot be read', async () => {
    render(
      <AppProviders>
        <PdfViewer load={() => Promise.reject(new Error('The file is damaged.'))} highlights={[]} label="Report" />
      </AppProviders>,
    );

    expect(await screen.findByRole('alert')).toHaveTextContent('The file is damaged.');
  });
});
