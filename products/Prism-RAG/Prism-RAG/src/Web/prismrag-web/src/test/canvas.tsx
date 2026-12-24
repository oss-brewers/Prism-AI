import { render, type RenderResult } from '@testing-library/react';
import { ReactFlowProvider } from '@xyflow/react';
import type { ReactElement } from 'react';

import { AppProviders, createQueryClient } from '@/app/AppProviders';
import { CanvasStoreProvider, type CanvasStore } from '@/canvas/canvasStore';

/**
 * Gives jsdom what the graph library reads of a laid-out page: jsdom lays nothing out, so sizes come from the style
 * and transforms are not computed. Called by the canvas tests only.
 */
export function stubLayoutForTheGraphLibrary(): void {
  class DOMMatrixReadOnlyStub {
    readonly m22: number;

    constructor(transform?: string) {
      const scale = /scale\(([\d.]+)\)/.exec(transform ?? '')?.[1];
      this.m22 = scale === undefined ? 1 : Number(scale);
    }
  }

  Object.assign(globalThis, { DOMMatrixReadOnly: DOMMatrixReadOnlyStub });
  Object.defineProperties(HTMLElement.prototype, {
    offsetHeight: {
      configurable: true,
      get(this: HTMLElement) {
        return Number.parseFloat(this.style.height) || 1;
      },
    },
    offsetWidth: {
      configurable: true,
      get(this: HTMLElement) {
        return Number.parseFloat(this.style.width) || 1;
      },
    },
  });
  Object.assign(SVGElement.prototype, { getBBox: () => ({ x: 0, y: 0, width: 0, height: 0 }) });
}

/** Renders a canvas component with an editor's store, inside the application's providers and the graph library's. */
export function renderCanvas(ui: ReactElement, store: CanvasStore, queryClient = createQueryClient()): RenderResult {
  return render(
    <AppProviders queryClient={queryClient}>
      <CanvasStoreProvider value={store}>
        <ReactFlowProvider>
          <div style={{ width: '1200px', height: '800px' }}>{ui}</div>
        </ReactFlowProvider>
      </CanvasStoreProvider>
    </AppProviders>,
  );
}

/** The value, which a test expects to be there: it fails the test with a clear message when it is not. */
export function defined<T>(value: T | null | undefined, what = 'value'): T {
  if (value === null || value === undefined) {
    throw new Error(`Expected a ${what}, found none.`);
  }

  return value;
}
