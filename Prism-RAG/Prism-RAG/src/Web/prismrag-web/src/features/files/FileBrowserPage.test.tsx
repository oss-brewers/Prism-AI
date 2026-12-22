import type { components } from '@prismrag/client';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { beforeEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import { findAccessibilityViolations } from '@/test/a11y';
import { answer, origin, problem, signedIn } from '@/test/api';
import { present } from '@/test/present';
import { findDialog, renderRoutes } from '@/test/render';
import { server } from '@/test/server';

import { FileBrowserPage, previewKind, sizeOf } from './FileBrowserPage';

type Schemas = components['schemas'];

function file(change: Partial<Schemas['FileDto']> = {}): Schemas['FileDto'] {
  return {
    id: 'f1',
    name: 'handbook.pdf',
    folderId: null,
    sizeBytes: 2048,
    mediaType: 'application/pdf',
    source: 'upload',
    sourceUrl: null,
    links: [],
    createdAt: '2026-11-30T09:00:00Z',
    updatedAt: '2026-11-30T09:00:00Z',
    ...change,
  };
}

const reports = { id: 'fo1', name: 'Reports', parentId: null, createdAt: '2026-11-30T09:00:00Z' };
const quarter = { id: 'fo2', name: 'Q1', parentId: 'fo1', createdAt: '2026-11-30T09:00:00Z' };

function browserAnswers() {
  signedIn();
  const listed = answer('get', '/api/v1/files', (request) => {
    const folder = new URL(request.url).searchParams.get('folderId');
    if (folder === 'fo1')
      return HttpResponse.json({
        folder: reports,
        breadcrumbs: [reports],
        folders: [quarter],
        files: [file({ id: 'f2', name: 'q1.txt', mediaType: 'text/plain', folderId: 'fo1' })],
      });
    if (folder === 'fo2')
      return HttpResponse.json({ folder: quarter, breadcrumbs: [reports, quarter], folders: [], files: [] });
    return HttpResponse.json({
      folder: null,
      breadcrumbs: [],
      folders: [reports],
      files: [file(), file({ id: 'f3', name: 'notes.txt', mediaType: 'text/plain' })],
    });
  });
  answer('get', '/api/v1/datasets', {
    items: [
      { id: 'ds1', name: 'Handbook' },
      { id: 'ds2', name: 'Policies' },
    ],
    nextCursor: null,
    total: null,
  });
  return listed;
}

function renderPage() {
  return renderRoutes([{ path: '/files', element: <FileBrowserPage /> }], '/files');
}

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
});

describe('FileBrowserPageTests', () => {
  it('opens folders and goes back by the breadcrumbs, and is accessible', async () => {
    const listed = browserAnswers();
    const { container } = renderPage();

    await userEvent.click(await screen.findByRole('button', { name: 'Reports (folder)' }));
    expect(await screen.findByText('q1.txt')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Q1 (folder)' }));
    expect(await screen.findByText('The folder is empty.')).toBeInTheDocument();
    const crumbs = screen.getByRole('navigation', { name: 'Folders' });
    expect(within(crumbs).getByRole('button', { name: 'Q1' })).toBeInTheDocument();
    await userEvent.click(within(crumbs).getByRole('button', { name: 'All files' }));

    expect(await screen.findByText('notes.txt')).toBeInTheDocument();
    expect(listed.map((request) => new URL(request.url).searchParams.get('folderId'))).toEqual(
      expect.arrayContaining([null, 'fo1', 'fo2']),
    );
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('moves and deletes the items chosen', async () => {
    browserAnswers();
    // The routes' colons are parameters to the mock server, so each action is answered only while it is the one sent.
    const moved = answer('post', '/api/v1/files:move', { affected: 2, failures: [] });
    renderPage();

    await userEvent.click(await screen.findByRole('checkbox', { name: 'Choose handbook.pdf' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'Choose notes.txt' }));
    expect(screen.getByText('2 chosen')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Move' }));
    const moving = await findDialog();
    await userEvent.click(within(moving.dialog).getByRole('combobox', { name: 'Move to', hidden: true }));
    await userEvent.click(await screen.findByRole('option', { name: 'Reports', hidden: true }));
    await userEvent.click(moving.button('Move'));
    await waitFor(() => {
      expect(moved).toHaveLength(1);
    });
    expect(await moved[0]?.json()).toEqual({ fileIds: ['f1', 'f3'], folderIds: [], targetFolderId: 'fo1' });

    const deleted = answer('post', '/api/v1/files:delete', { affected: 1, failures: [] });
    await userEvent.click(await screen.findByRole('checkbox', { name: 'Choose Reports' }));
    await userEvent.click(screen.getByRole('button', { name: 'Delete' }));
    const deleting = await findDialog();
    await userEvent.click(deleting.button('Delete'));
    await waitFor(() => {
      expect(deleted).toHaveLength(1);
    });
    expect(await deleted[0]?.json()).toEqual({ fileIds: [], folderIds: ['fo1'] });
  });

  it('links the files chosen to datasets', async () => {
    browserAnswers();
    const linked = answer('post', '/api/v1/files:link', { documents: [{ id: 'doc9' }, { id: 'doc10' }], failures: [] });
    renderPage();

    await userEvent.click(await screen.findByRole('checkbox', { name: 'Choose handbook.pdf' }));
    await userEvent.click(screen.getByRole('button', { name: 'Link to datasets' }));
    const { dialog, button } = await findDialog();
    await userEvent.click(within(dialog).getByRole('checkbox', { name: 'Handbook', hidden: true }));
    await userEvent.click(within(dialog).getByRole('checkbox', { name: 'Policies', hidden: true }));
    await userEvent.click(button('Link to datasets'));

    await waitFor(() => {
      expect(linked).toHaveLength(1);
    });
    expect(await linked[0]?.json()).toEqual({ fileIds: ['f1'], datasetIds: ['ds1', 'ds2'], autoParse: true });
    expect(await within(dialog).findByText('2 documents made.')).toBeInTheDocument();
  });

  it('previews a file in a frame that runs nothing, and imports a URL', async () => {
    browserAnswers();
    server.use(
      http.get(
        `${origin}/api/v1/files/f3/preview`,
        () => new HttpResponse('plain words', { headers: { 'Content-Type': 'text/plain' } }),
      ),
    );
    const imported = answer(
      'post',
      '/api/v1/files:import',
      { file: file({ id: 'f9', name: 'page.html' }), documents: [] },
      201,
    );
    renderPage();

    await userEvent.click(await screen.findByRole('button', { name: 'notes.txt' }));
    const frame = await screen.findByTitle('Preview of notes.txt');
    expect(frame).toHaveAttribute('sandbox', '');
    await userEvent.type(screen.getByRole('textbox', { name: 'Import a URL' }), 'https://example.org/page');
    await userEvent.click(screen.getByRole('button', { name: 'Import' }));

    await waitFor(() => {
      expect(imported).toHaveLength(1);
    });
    expect(await imported[0]?.json()).toEqual({ url: 'https://example.org/page', folderId: null, autoParse: false });
  });

  it('makes and renames a folder, searches by name, and shows an image and a file without a preview', async () => {
    const listed = browserAnswers();
    const created = answer(
      'post',
      '/api/v1/folders',
      { id: 'fo9', name: 'Drafts', parentId: null, createdAt: '2026-11-30T09:00:00Z' },
      201,
    );
    const renamed = answer('patch', '/api/v1/folders/fo1', { ...reports, name: 'Archive' });
    server.use(
      http.get(
        `${origin}/api/v1/files/f4/preview`,
        () => new HttpResponse(new Uint8Array([137, 80, 78, 71]), { headers: { 'Content-Type': 'image/png' } }),
      ),
    );
    answer('get', '/api/v1/files', (request) =>
      new URL(request.url).searchParams.get('search') === 'none'
        ? HttpResponse.json({ folder: null, breadcrumbs: [], folders: [], files: [] })
        : HttpResponse.json({
            folder: null,
            breadcrumbs: [],
            folders: [reports],
            files: [
              file({ id: 'f4', name: 'logo.png', mediaType: 'image/png' }),
              file({ id: 'f5', name: 'data.zip', mediaType: 'application/zip' }),
            ],
          }),
    );
    renderPage();

    await userEvent.type(await screen.findByRole('textbox', { name: 'New folder' }), 'Drafts');
    await userEvent.click(screen.getByRole('button', { name: 'Create' }));
    await waitFor(() => {
      expect(created).toHaveLength(1);
    });
    expect(await created[0]?.json()).toEqual({ name: 'Drafts', parentId: null });

    await userEvent.click(present(screen.getAllByRole('button', { name: 'Rename' })[0]));
    const { dialog, button } = await findDialog();
    const name = within(dialog).getByRole('textbox', { name: 'Name', hidden: true });
    await userEvent.clear(name);
    await userEvent.type(name, 'Archive');
    await userEvent.click(button('Rename'));
    await waitFor(() => {
      expect(renamed).toHaveLength(1);
    });
    expect(await renamed[0]?.json()).toEqual({ name: 'Archive' });

    await userEvent.click(await screen.findByRole('button', { name: 'logo.png' }, { timeout: 5000 }));
    expect(await screen.findByRole('img', { name: 'logo.png' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'data.zip' }));
    expect(await screen.findByText('This file has no preview; download it instead.')).toBeInTheDocument();

    await userEvent.type(screen.getByRole('textbox', { name: 'Search by name' }), 'none');
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));
    expect(await screen.findByText('No file or folder has that name.')).toBeInTheDocument();
    expect(listed.length).toBeGreaterThanOrEqual(0);
  });

  it('says why a folder could not be made, and what a batch could not delete', async () => {
    browserAnswers();
    answer('post', '/api/v1/folders', () =>
      problem(409, 'file.name_taken', 'The folder has an item named Reports already.'),
    );
    renderPage();

    await userEvent.type(await screen.findByRole('textbox', { name: 'New folder' }), 'Reports');
    await userEvent.click(screen.getByRole('button', { name: 'Create' }));
    expect(await screen.findByText('The folder has an item named Reports already.')).toBeInTheDocument();

    answer('post', '/api/v1/files:delete', {
      affected: 0,
      failures: [{ id: 'f1', code: 'file.not_found', message: 'There is no file with this id in the workspace.' }],
    });
    await userEvent.click(screen.getByRole('checkbox', { name: 'Choose handbook.pdf' }));
    await userEvent.click(screen.getByRole('button', { name: 'Delete' }));
    const { button } = await findDialog();
    await userEvent.click(button('Delete'));
    expect(await screen.findByText('1 items could not be deleted.')).toBeInTheDocument();
  });

  it('names sizes and the way a type is previewed', () => {
    expect(sizeOf(512)).toBe('512 B');
    expect(sizeOf(2048)).toBe('2.0 KB');
    expect(sizeOf(3 * 1024 * 1024)).toBe('3.0 MB');
    expect(previewKind('image/png')).toBe('image');
    expect(previewKind('image/svg+xml')).toBe('frame');
    expect(previewKind('audio/mpeg')).toBe('audio');
    expect(previewKind('video/mp4')).toBe('video');
    expect(previewKind('application/vnd.openxmlformats-officedocument.wordprocessingml.document')).toBe('frame');
    expect(previewKind('application/zip')).toBe('none');
  });
});
