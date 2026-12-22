import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { MemoryRouter } from 'react-router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { SourceRef } from '@/api/assistants';
import { useSessionStore } from '@/api/client';
import { AppProviders } from '@/app/AppProviders';
import { origin, problem, signedIn } from '@/test/api';
import { server } from '@/test/server';

import { atPage, SourceViewer } from './SourceViewer';

const reference: SourceRef = {
  id: 1,
  kind: 'corpus',
  chunkId: 'c1',
  document: 'doc1',
  documentName: 'Leave policy.pdf',
  dataset: 'ds1',
  pages: [3, 4],
  positions: null,
  score: 0.9,
  sourceUrl: null,
  text: 'Annual leave is twenty-five days a year.',
};

/** A tab as `window.open` gives it, recording where it was sent. */
function fakeTab() {
  return { opener: {} as unknown, location: { href: '' }, close: vi.fn() };
}

function renderViewer(onClose = vi.fn()) {
  render(
    <AppProviders>
      <MemoryRouter>
        <SourceViewer reference={reference} onClose={onClose} />
      </MemoryRouter>
    </AppProviders>,
  );
  return onClose;
}

const contentPath = `${origin}/api/v1/datasets/ds1/documents/doc1/content`;

beforeEach(() => {
  useSessionStore.getState().setWorkspace('ws_team');
  useSessionStore.getState().setAntiforgery(undefined);
  signedIn();
  URL.createObjectURL = vi.fn(() => 'blob:document');
});

afterEach(() => {
  vi.restoreAllMocks();
  useSessionStore.getState().setWorkspace(undefined);
});

describe('SourceViewerTests', () => {
  it('shows the passage and pages, and opens the document at the first cited page, fetched in the workspace', async () => {
    const tab = fakeTab();
    vi.spyOn(window, 'open').mockReturnValue(tab as unknown as Window);
    const requests: Request[] = [];
    server.use(
      http.get(contentPath, ({ request }) => {
        requests.push(request);
        return new HttpResponse(new TextEncoder().encode('%PDF'), { headers: { 'Content-Type': 'application/pdf' } });
      }),
    );
    renderViewer();

    const dialog = await screen.findByRole('dialog', { hidden: true });
    expect(within(dialog).getByText('Pages 3, 4')).toBeInTheDocument();
    expect(within(dialog).getByText('Annual leave is twenty-five days a year.')).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Open the document at page 3', hidden: true }));

    await waitFor(() => {
      expect(tab.location.href).toBe('blob:document#page=3');
    });
    expect(tab.opener).toBeNull();
    expect(requests[0]?.headers.get('X-Workspace-Id')).toBe('ws_team');
  });

  it('says why when the document cannot be fetched, and closes the tab it opened', async () => {
    const tab = fakeTab();
    vi.spyOn(window, 'open').mockReturnValue(tab as unknown as Window);
    server.use(http.get(contentPath, () => problem(404, 'document.not_found', 'The document was deleted.')));
    const onClose = renderViewer();

    const dialog = await screen.findByRole('dialog', { hidden: true });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Open the document at page 3', hidden: true }));

    expect(await within(dialog).findByText('The document was deleted.')).toBeInTheDocument();
    expect(tab.location.href).toBe('');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Close', hidden: true }));
    expect(onClose).toHaveBeenCalled();
  });

  it('points at a page only when there is one', () => {
    expect(atPage('blob:x', 2)).toBe('blob:x#page=2');
    expect(atPage('blob:x', undefined)).toBe('blob:x');
  });
});
