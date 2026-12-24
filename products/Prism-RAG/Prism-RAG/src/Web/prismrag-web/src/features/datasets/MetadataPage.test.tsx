import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import { findAccessibilityViolations } from '@/test/a11y';
import { answer, problem, signedIn } from '@/test/api';
import { findDialog, renderRoutes } from '@/test/render';
import { present } from '@/test/present';

import { document } from './datasetFixtures';
import { MetadataPage, valueOf } from './MetadataPage';

function metadataAnswers() {
  signedIn();
  answer('get', '/api/v1/datasets/ds1/metadata', {
    documents: 2,
    fields: [
      {
        name: 'department',
        type: 'text',
        description: 'The department',
        configured: true,
        documents: 2,
        values: [{ value: 'Finance', count: 2 }],
      },
      {
        name: 'year',
        type: 'number',
        description: null,
        configured: false,
        documents: 1,
        values: [{ value: '2024', count: 1 }],
      },
    ],
  });
  answer('get', '/api/v1/datasets/ds1/documents', {
    items: [document(), document({ id: 'doc2', name: 'pay.txt' })],
    nextCursor: null,
    total: null,
  });
}

function renderPage() {
  return renderRoutes([{ path: '/datasets/:datasetId/metadata', element: <MetadataPage /> }], '/datasets/ds1/metadata');
}

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
});

describe('MetadataPageTests', () => {
  it('lists the fields with their type, documents and values, and is accessible', async () => {
    metadataAnswers();
    const { container } = renderPage();

    const table = await screen.findByRole('table', { name: 'Metadata fields' });
    expect(within(table).getByText('Finance (2)')).toBeInTheDocument();
    expect(within(table).getByText('Number')).toBeInTheDocument();
    expect(within(table).getByText('Configured')).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('sets a value on the documents chosen, typed as JSON where it reads as JSON, and removes a field from them', async () => {
    metadataAnswers();
    const updates = answer('patch', '/api/v1/datasets/ds1/metadata', { affected: 2, notFound: [] });
    renderPage();

    await userEvent.click(await screen.findByRole('checkbox', { name: 'leave.txt' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'pay.txt' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Field' }), 'year');
    await userEvent.type(screen.getByRole('textbox', { name: 'Value' }), '2025');
    await userEvent.click(screen.getByRole('button', { name: 'Set the value' }));
    await waitFor(() => {
      expect(updates).toHaveLength(1);
    });
    expect(await updates[0]?.json()).toEqual({ documentIds: ['doc1', 'doc2'], set: { year: 2025 } });
    expect(await screen.findByText('2 documents changed.')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Remove the field' }));
    await waitFor(() => {
      expect(updates).toHaveLength(2);
    });
    expect(await updates[1]?.json()).toEqual({ documentIds: ['doc1', 'doc2'], remove: ['year'] });
  });

  it('adds, renames and deletes fields', async () => {
    metadataAnswers();
    const added = answer(
      'post',
      '/api/v1/datasets/ds1/metadata/fields',
      { name: 'region', type: 'list', description: null, configured: true, documents: 0, values: [] },
      201,
    );
    const renamed = answer('patch', '/api/v1/datasets/ds1/metadata/fields/department', { documents: 2, fields: [] });
    const deleted = answer('delete', '/api/v1/datasets/ds1/metadata/fields/year', null, 204);
    renderPage();

    await userEvent.type(await screen.findByRole('textbox', { name: 'Name' }), 'region');
    await userEvent.click(screen.getByRole('combobox', { name: 'Type' }));
    await userEvent.click(screen.getByRole('option', { name: 'List' }));
    await userEvent.click(screen.getByRole('button', { name: 'Add' }));
    await waitFor(() => {
      expect(added).toHaveLength(1);
    });
    expect(await added[0]?.json()).toEqual({ name: 'region', type: 'list' });

    const table = screen.getByRole('table', { name: 'Metadata fields' });
    await userEvent.click(present(within(table).getAllByRole('button', { name: 'Rename' })[0]));
    const form = screen.getByRole('form', { name: 'Rename department' });
    await userEvent.clear(within(form).getByRole('textbox', { name: 'New name' }));
    await userEvent.type(within(form).getByRole('textbox', { name: 'New name' }), 'unit');
    await userEvent.click(within(form).getByRole('button', { name: 'Rename' }));
    await waitFor(() => {
      expect(renamed).toHaveLength(1);
    });
    expect(await renamed[0]?.json()).toEqual({ name: 'unit' });

    await userEvent.click(
      present(
        within(screen.getByRole('table', { name: 'Metadata fields' })).getAllByRole('button', { name: 'Delete' })[1],
      ),
    );
    const { button } = await findDialog();
    await userEvent.click(button('Delete'));
    await waitFor(() => {
      expect(deleted).toHaveLength(1);
    });
  });

  it('cancels a rename and a deletion, and says why a change was refused', async () => {
    metadataAnswers();
    answer('patch', '/api/v1/datasets/ds1/metadata', () =>
      problem(400, 'metadata.invalid', 'Name each field with letters, digits and underscores.'),
    );
    answer('post', '/api/v1/datasets/ds1/metadata/fields', () =>
      problem(400, 'metadata.invalid', 'The dataset has a field region already.'),
    );
    renderPage();

    const table = await screen.findByRole('table', { name: 'Metadata fields' });
    await userEvent.click(present(within(table).getAllByRole('button', { name: 'Rename' })[0]));
    await userEvent.click(
      within(screen.getByRole('form', { name: 'Rename department' })).getByRole('button', { name: 'Cancel' }),
    );
    expect(screen.queryByRole('form', { name: 'Rename department' })).not.toBeInTheDocument();
    await userEvent.click(present(within(table).getAllByRole('button', { name: 'Delete' })[0]));
    const { button } = await findDialog();
    await userEvent.click(button('Cancel'));

    await userEvent.type(screen.getByRole('textbox', { name: 'Name' }), 'region');
    await userEvent.click(screen.getByRole('button', { name: 'Add' }));
    expect(await screen.findByText('The dataset has a field region already.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('checkbox', { name: 'leave.txt' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'leave.txt' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'leave.txt' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Field' }), 'bad key');
    await userEvent.click(screen.getByRole('button', { name: 'Set the value' }));
    expect(await screen.findByText('Name each field with letters, digits and underscores.')).toBeInTheDocument();
  });

  it('reads a value as JSON where it is JSON, and as text otherwise', () => {
    expect(valueOf('2024')).toBe(2024);
    expect(valueOf('true')).toBe(true);
    expect(valueOf('["a","b"]')).toEqual(['a', 'b']);
    expect(valueOf(' Finance ')).toBe('Finance');
  });
});
