import { fireEvent, screen, within } from '@testing-library/react';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/api/problems';
import { announced } from '@/lib/announce';
import { usePreferences } from '@/lib/preferences';
import { expectAccessible } from '@/test/a11y';
import { renderUi } from '@/test/render';
import { BulkBar } from './BulkBar';
import { DataTable, virtualiseFrom, type DataColumn } from './DataTable';
import { FilterBar } from './FilterBar';
import { Button } from './primitives';
import { EmptyState } from './States';

interface Row {
  id: string;
  name: string;
  runs: number;
}

const rows: Row[] = [
  { id: 'a', name: 'support-chat', runs: 120 },
  { id: 'b', name: 'invoice-intake', runs: 8 },
  { id: 'c', name: 'triage-api', runs: 45 },
];

const columns: DataColumn<Row>[] = [
  { id: 'name', header: 'Name', cell: (r) => r.name, sortValue: (r) => r.name },
  { id: 'runs', header: 'Runs', cell: (r) => r.runs, sortValue: (r) => r.runs, align: 'end' },
];

const names = () => screen.getAllByRole('row').slice(1).map((r) => within(r).getAllByRole('cell')[0]?.textContent ?? '');

function Selectable({ onBulk }: { onBulk: (ids: string[]) => void }) {
  const [selected, setSelected] = useState<Set<string>>(new Set());
  return (
    <>
      {selected.size > 0 && <BulkBar count={selected.size} onClear={() => setSelected(new Set())}><Button onClick={() => onBulk([...selected])}>Disable</Button></BulkBar>}
      <DataTable label="Apps" columns={columns} rows={rows} getRowId={(r) => r.id} empty={null} selection={{ selected, onChange: setSelected }}
        rowLabel={(r) => r.name} rowActions={(r) => [{ id: 'open', label: `Open ${r.name}`, onSelect: () => undefined }]} />
    </>
  );
}

describe('DataTable', () => {
  it('sorts by a header, both ways', async () => {
    const { user } = renderUi(<DataTable label="Apps" columns={columns} rows={rows} getRowId={(r) => r.id} empty={null} />);
    expect(names()).toEqual(['support-chat', 'invoice-intake', 'triage-api']);
    await user.click(screen.getByRole('button', { name: /^Runs/ }));
    expect(names()).toEqual(['invoice-intake', 'triage-api', 'support-chat']);
    expect(screen.getByRole('columnheader', { name: /Runs/ })).toHaveAttribute('aria-sort', 'ascending');
    await user.click(screen.getByRole('button', { name: /^Runs/ }));
    expect(names()).toEqual(['support-chat', 'triage-api', 'invoice-intake']);
    await expectAccessible();
  });

  it('selects rows by their boxes and by Shift-click, and the bulk bar acts on them', async () => {
    const onBulk = vi.fn();
    const { user } = renderUi(<Selectable onBulk={onBulk} />);
    await user.click(screen.getByRole('checkbox', { name: 'Select support-chat' }));
    expect(screen.getByRole('toolbar', { name: 'Actions for the selected rows' })).toHaveTextContent('1 selected');
    await user.keyboard('{Shift>}');
    await user.click(screen.getByRole('checkbox', { name: 'Select triage-api' }));
    await user.keyboard('{/Shift}');
    expect(screen.getByText('3 selected')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Disable' }));
    expect(onBulk).toHaveBeenCalledWith(['a', 'b', 'c']);
    await user.click(screen.getByRole('checkbox', { name: 'Select all rows' }));
    expect(screen.queryByRole('toolbar')).not.toBeInTheDocument();
    await expectAccessible();
  });

  it('offers a row\'s actions in its menu and on right-click', async () => {
    const { user } = renderUi(<Selectable onBulk={() => undefined} />);
    await user.click(screen.getByRole('button', { name: 'Actions for triage-api' }));
    expect(await screen.findByRole('menuitem', { name: 'Open triage-api' })).toBeInTheDocument();
    await user.keyboard('{Escape}');
    fireEvent.contextMenu(screen.getByRole('row', { name: /invoice-intake/ }), { clientX: 5, clientY: 5 });
    expect(await screen.findByRole('menuitem', { name: 'Open invoice-intake' })).toBeInTheDocument();
  });

  it('moves a column with Alt and an arrow, and keeps the order and widths per person', async () => {
    const { user } = renderUi(<DataTable label="Apps" columns={columns} rows={rows} getRowId={(r) => r.id} empty={null} persistKey="apps" />);
    screen.getByRole('button', { name: /^Name/ }).focus();
    await user.keyboard('{Alt>}{ArrowRight}{/Alt}');
    expect(screen.getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Runs', 'Name']);
    expect(usePreferences.getState().columns.apps?.order).toEqual(['runs', 'name']);
    await vi.waitFor(() => expect(announced()).toBe('Moved Name to position 2'));
    const handle = screen.getByRole('separator', { name: 'Resize the Name column' });
    handle.focus();
    await user.keyboard('{ArrowRight}');
    expect(usePreferences.getState().columns.apps?.widths?.name).toBe(176);
  });

  it('says what the list is for when empty, and offers Clear filters when a filter hides everything', async () => {
    const onClear = vi.fn();
    const { user, rerender } = renderUi(<DataTable label="Apps" columns={columns} rows={[]} getRowId={(r) => r.id} empty={<EmptyState title="No apps yet" />} />);
    expect(screen.getByRole('heading', { name: 'No apps yet' })).toBeInTheDocument();
    rerender(<DataTable label="Apps" columns={columns} rows={[]} getRowId={(r) => r.id} empty={null} filtered onClearFilters={onClear} />);
    expect(await screen.findByText('Nothing matches these filters')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Clear filters' }));
    expect(onClear).toHaveBeenCalled();
  });

  it('fails in words with Retry', async () => {
    const onRetry = vi.fn();
    const { user } = renderUi(<DataTable label="Apps" columns={columns} rows={undefined} getRowId={(r) => r.id} empty={null}
      error={new ApiError({ status: 503, code: 'studio.plane.unavailable', title: 'x', retryable: true, details: { component: 'Prism-Agents' } })} onRetry={onRetry} />);
    expect(screen.getByRole('alert')).toHaveTextContent("Prism-Agents isn't answering.");
    await user.click(screen.getByRole('button', { name: 'Try again' }));
    expect(onRetry).toHaveBeenCalled();
  });

  it('draws only the rows in view past 200, and offers more rows', async () => {
    const many = Array.from({ length: virtualiseFrom + 300 }, (_, i) => ({ id: `r${i}`, name: `row ${i}`, runs: i }));
    const onLoadMore = vi.fn();
    const { user } = renderUi(<DataTable label="Runs" columns={columns} rows={many} getRowId={(r) => r.id} empty={null} hasMore onLoadMore={onLoadMore} />);
    expect(screen.getAllByRole('row').length).toBeLessThan(100);
    expect(screen.getByRole('table')).toHaveAttribute('aria-rowcount', String(many.length + 1));
    await user.click(screen.getByRole('button', { name: 'Show more' }));
    expect(onLoadMore).toHaveBeenCalled();
  });
});

describe('FilterBar', () => {
  function Bar({ onSearch }: { onSearch: (v: string) => void }) {
    const [state, setState] = useState<string[]>([]);
    return (
      <FilterBar search="" onSearch={onSearch} searchLabel="Search apps" onClear={() => setState([])}
        filters={[{ id: 'state', label: 'State', options: [{ value: 'live', label: 'Live' }, { value: 'draft', label: 'Draft' }], selected: state, onChange: setState }]} />
    );
  }

  it('searches after typing pauses, focuses with /, filters by chips and clears', async () => {
    const onSearch = vi.fn();
    const { user } = renderUi(<Bar onSearch={onSearch} />);
    await user.keyboard('/');
    expect(screen.getByRole('searchbox', { name: 'Search apps' })).toHaveFocus();
    await user.keyboard('chat');
    await vi.waitFor(() => expect(onSearch).toHaveBeenCalledWith('chat'));
    expect(onSearch).toHaveBeenCalledTimes(1);
    await user.click(screen.getByRole('button', { name: 'State' }));
    await user.click(await screen.findByRole('menuitemcheckbox', { name: 'Live' }));
    await user.keyboard('{Escape}');
    expect(screen.getByRole('button', { name: 'State (1)' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Remove filter Live' }));
    expect(screen.getByRole('button', { name: 'State' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Clear filters' }));
    expect(screen.getByRole('searchbox')).toHaveValue('');
    await expectAccessible();
  });
});
