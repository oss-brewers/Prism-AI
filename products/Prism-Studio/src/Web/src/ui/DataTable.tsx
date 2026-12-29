// The grid of a list (design 12, section 5.1; L10, sections 4 and 7). Headers sort; the first column is the object's name; a check column when
// a bulk action exists, with Ctrl- and Shift-click; a row's actions in its overflow menu and on right-click or Shift+F10; skeleton rows after
// 150 ms; the empty, filtered-empty and failed states; more rows as the person scrolls; over 200 rows, only those in view are drawn. Columns
// are resized by their divider and reordered by dragging their header, by Alt+←/→ or by the header's menu, and kept per person and grid.
import {
  Button, makeStyles, mergeClasses, Table, TableBody, TableCell, TableHeader, TableHeaderCell, TableRow, TableSelectionCell, tokens,
} from '@fluentui/react-components';
import { closestCenter, DndContext, PointerSensor, useSensor, useSensors, type DragEndEvent } from '@dnd-kit/core';
import { horizontalListSortingStrategy, SortableContext, useSortable } from '@dnd-kit/sortable';
import { CSS } from '@dnd-kit/utilities';
import { useVirtualizer } from '@tanstack/react-virtual';
import { FilterDismissRegular } from '@fluentui/react-icons';
import { useEffect, useMemo, useRef, useState, type KeyboardEvent, type MouseEvent, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { announce } from '@/lib/announce';
import { usePreferences } from '@/lib/preferences';
import { ContextMenu, ActionMenu, type MenuAction } from './Menus';
import { ResizeHandle } from './ResizeHandle';
import { EmptyState, ErrorState, SkeletonRows, useDelayed } from './States';
import { useDensity } from './StudioProvider';

export const virtualiseFrom = 200;

export interface DataColumn<T> {
  id: string;
  header: string;
  cell: (row: T) => ReactNode;
  /** Makes the column sortable. */
  sortValue?: (row: T) => string | number;
  /** Numbers are right-aligned (end). */
  align?: 'start' | 'end';
  width?: number;
  minWidth?: number;
}

export interface DataTableProps<T> {
  /** The table's accessible name ("Solutions"). */
  label: string;
  columns: readonly DataColumn<T>[];
  rows: readonly T[] | undefined;
  getRowId: (row: T) => string;
  /** Where columns are kept ("solutions"); without it they are not kept. */
  persistKey?: string;
  isLoading?: boolean;
  error?: unknown;
  onRetry?: () => void;
  /** Shown when there are no rows and no filter is set: what the list is for and the action that fills it. */
  empty: ReactNode;
  /** True when a filter is set, so that no rows means "nothing matches". */
  filtered?: boolean;
  onClearFilters?: () => void;
  selection?: { selected: ReadonlySet<string>; onChange: (selected: Set<string>) => void };
  rowActions?: (row: T) => MenuAction[];
  /** The label of a row's menu ("Actions for support-chat"). */
  rowLabel?: (row: T) => string;
  hasMore?: boolean;
  onLoadMore?: () => void;
  defaultSort?: { column: string; direction: 'ascending' | 'descending' };
}

const useStyles = makeStyles({
  wrap: { display: 'grid', gap: tokens.spacingVerticalS, minWidth: 0 },
  scroller: { overflowX: 'auto', minWidth: 0 },
  virtual: { overflowY: 'auto', maxHeight: '70vh' },
  table: { tableLayout: 'fixed', minWidth: '100%' },
  comfortable: { height: '40px' },
  compact: { height: '32px' },
  end: { textAlign: 'end', justifyContent: 'flex-end', fontVariantNumeric: 'tabular-nums' },
  headerInner: { display: 'flex', alignItems: 'center', width: '100%' },
  header: { position: 'relative', touchAction: 'none' },
  resize: { position: 'absolute', insetBlock: 0, insetInlineEnd: '-4px', zIndex: 1 },
  actions: { width: '48px' },
  select: { width: '44px' },
  more: { justifySelf: 'center' },
  selectedRow: { backgroundColor: tokens.colorSubtleBackgroundSelected },
  hidden: { position: 'absolute', width: '1px', height: '1px', overflow: 'hidden', clip: 'rect(0 0 0 0)', whiteSpace: 'nowrap' },
});

function ordered<T>(columns: readonly DataColumn<T>[], order: readonly string[] | undefined): DataColumn<T>[] {
  if (!order) return [...columns];
  const byId = new Map(columns.map((c) => [c.id, c]));
  const known = order.filter((id) => byId.has(id)).map((id) => byId.get(id)!);
  return [...known, ...columns.filter((c) => !order.includes(c.id))];
}

function move<T>(list: readonly T[], from: number, to: number): T[] {
  const next = [...list];
  const [item] = next.splice(from, 1);
  next.splice(to, 0, item!);
  return next;
}

function HeaderCell<T>({ column, index, count, width, sortDirection, onSort, onResize, onMove }: {
  column: DataColumn<T>; index: number; count: number; width: number | undefined;
  sortDirection: 'ascending' | 'descending' | undefined; onSort: (() => void) | undefined;
  onResize: (width: number) => void; onMove: (to: number) => void;
}) {
  const { t } = useTranslation();
  const styles = useStyles();
  const { setNodeRef, listeners, transform, transition, isDragging } = useSortable({ id: column.id });
  const onKeyDown = (e: KeyboardEvent<HTMLElement>) => {
    if (!e.altKey) return;
    if (e.key === 'ArrowLeft' && index > 0) { e.preventDefault(); onMove(index - 1); }
    if (e.key === 'ArrowRight' && index < count - 1) { e.preventDefault(); onMove(index + 1); }
  };
  return (
    <TableHeaderCell
      ref={setNodeRef}
      {...listeners}
      onKeyDown={onKeyDown}
      className={mergeClasses(styles.header, column.align === 'end' && styles.end)}
      style={{ width, minWidth: column.minWidth, transform: CSS.Translate.toString(transform), transition, opacity: isDragging ? 0.6 : undefined }}
      sortable={onSort !== undefined}
      {...(sortDirection ? { sortDirection } : {})}
      onClick={onSort}
      aria-description={t('table.columnHint')}
      aside={
        <ResizeHandle className={styles.resize} label={t('table.resizeColumn', { column: column.header })} value={width ?? column.width ?? 160}
          min={column.minWidth ?? 64} max={800} defaultValue={column.width ?? 160} direction="grow" onChange={onResize} />
      }
    >
      {column.header}
    </TableHeaderCell>
  );
}

export function DataTable<T>(props: DataTableProps<T>) {
  const {
    label, columns, rows, getRowId, persistKey, isLoading = false, error, onRetry, empty, filtered = false, onClearFilters, selection,
    rowActions, rowLabel, hasMore = false, onLoadMore, defaultSort,
  } = props;
  const { t } = useTranslation();
  const styles = useStyles();
  const density = useDensity();
  const stored = usePreferences((s) => (persistKey === undefined ? undefined : s.columns[persistKey]));
  const setColumns = usePreferences((s) => s.setColumns);
  const [localWidths, setLocalWidths] = useState<Record<string, number>>({});
  const [localOrder, setLocalOrder] = useState<string[] | undefined>(undefined);
  const [sort, setSort] = useState(defaultSort);
  const anchor = useRef<string | null>(null);
  const scroller = useRef<HTMLDivElement>(null);
  const sentinel = useRef<HTMLDivElement>(null);
  const showSkeleton = useDelayed(isLoading && rows === undefined);
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 6 } }));

  const widths = persistKey === undefined ? localWidths : (stored?.widths ?? {});
  const visible = ordered(columns, persistKey === undefined ? localOrder : stored?.order);

  const saveColumns = (order: string[] | undefined, nextWidths: Record<string, number>) => {
    if (persistKey === undefined) {
      setLocalOrder(order);
      setLocalWidths(nextWidths);
    } else {
      setColumns(persistKey, { ...(order ? { order } : {}), widths: nextWidths });
    }
  };
  const moveColumn = (from: number, to: number) => {
    const next = move(visible, from, to);
    saveColumns(next.map((c) => c.id), widths);
    announce(t('table.columnMoved', { column: visible[from]!.header, position: to + 1 }));
  };

  const sorted = useMemo(() => {
    if (!rows) return [];
    const column = columns.find((c) => c.id === sort?.column);
    if (!column?.sortValue || !sort) return [...rows];
    const value = column.sortValue;
    const dir = sort.direction === 'ascending' ? 1 : -1;
    return [...rows].sort((a, b) => {
      const x = value(a);
      const y = value(b);
      return (typeof x === 'number' && typeof y === 'number' ? x - y : String(x).localeCompare(String(y))) * dir;
    });
  }, [rows, columns, sort]);

  const virtual = sorted.length > virtualiseFrom;
  const rowHeight = density === 'compact' ? 32 : 40;
  // TanStack Virtual returns functions the React compiler cannot memoise; this component is not compiled, which is what it needs.
  // eslint-disable-next-line react-hooks/incompatible-library
  const virtualizer = useVirtualizer({
    count: virtual ? sorted.length : 0,
    getScrollElement: () => scroller.current,
    estimateSize: () => rowHeight,
    overscan: 10,
  });

  useEffect(() => {
    if (!hasMore || !onLoadMore || typeof IntersectionObserver === 'undefined' || !sentinel.current) return undefined;
    const observer = new IntersectionObserver((entries) => { if (entries.some((e) => e.isIntersecting)) onLoadMore(); });
    observer.observe(sentinel.current);
    return () => observer.disconnect();
  }, [hasMore, onLoadMore]);

  if (error !== undefined && error !== null && rows === undefined) return <ErrorState error={error} {...(onRetry ? { onRetry } : {})} />;
  if (rows === undefined) return showSkeleton ? <SkeletonRows label={t('table.loading', { label })} /> : null;
  if (rows.length === 0) {
    if (filtered) {
      return (
        <EmptyState icon={FilterDismissRegular} title={t('table.noMatches')}
          action={onClearFilters && <Button onClick={onClearFilters}>{t('filter.clear')}</Button>} />
      );
    }
    return <>{empty}</>;
  }

  const ids = sorted.map(getRowId);
  const selected = selection?.selected ?? new Set<string>();
  const allSelected = ids.length > 0 && ids.every((id) => selected.has(id));
  const someSelected = !allSelected && ids.some((id) => selected.has(id));

  const select = (id: string, event: MouseEvent | KeyboardEvent | undefined) => {
    if (!selection) return;
    const next = new Set(selection.selected);
    if (event?.shiftKey && anchor.current !== null) {
      const a = ids.indexOf(anchor.current);
      const b = ids.indexOf(id);
      for (const rid of ids.slice(Math.min(a, b), Math.max(a, b) + 1)) next.add(rid);
    } else if (next.has(id)) next.delete(id);
    else next.add(id);
    anchor.current = id;
    selection.onChange(next);
  };

  const renderRow = (row: T) => {
    const id = getRowId(row);
    const isSelected = selected.has(id);
    const actions = rowActions?.(row) ?? [];
    return (
      <ContextMenu key={id} actions={actions}>
        {(target) => (
          <TableRow {...target} aria-selected={selection ? isSelected : undefined}
            className={mergeClasses(density === 'compact' ? styles.compact : styles.comfortable, isSelected && styles.selectedRow)}
            onClick={(e) => { if (selection && (e.ctrlKey || e.metaKey || e.shiftKey)) { e.preventDefault(); select(id, e); } }}>
            {selection && (
              <TableSelectionCell checked={isSelected} onClick={(e) => { e.stopPropagation(); select(id, e); }}
                checkboxIndicator={{ 'aria-label': t('table.selectRow', { name: rowLabel?.(row) ?? id }) }} />
            )}
            {visible.map((c) => (
              <TableCell key={c.id} className={c.align === 'end' ? styles.end : undefined}>{c.cell(row)}</TableCell>
            ))}
            {rowActions && (
              <TableCell className={styles.actions}>
                <ActionMenu actions={actions} label={t('table.rowActions', { name: rowLabel?.(row) ?? id })} />
              </TableCell>
            )}
          </TableRow>
        )}
      </ContextMenu>
    );
  };

  const items = virtual ? virtualizer.getVirtualItems() : [];
  const span = visible.length + (selection ? 1 : 0) + (rowActions ? 1 : 0);
  const before = virtual && items.length > 0 ? items[0]!.start : 0;
  const after = virtual && items.length > 0 ? virtualizer.getTotalSize() - items[items.length - 1]!.end : 0;

  const onDragEnd = (event: DragEndEvent) => {
    const from = visible.findIndex((c) => c.id === event.active.id);
    const to = visible.findIndex((c) => c.id === event.over?.id);
    if (from >= 0 && to >= 0 && from !== to) moveColumn(from, to);
  };

  return (
    <div className={styles.wrap}>
      <div ref={scroller} className={mergeClasses(styles.scroller, virtual && styles.virtual)}>
        <Table aria-label={label} className={styles.table} size={density === 'compact' ? 'small' : 'medium'} aria-rowcount={virtual ? sorted.length + 1 : undefined}>
          <TableHeader>
            <DndContext sensors={sensors} collisionDetection={closestCenter} onDragEnd={onDragEnd}>
              <SortableContext items={visible.map((c) => c.id)} strategy={horizontalListSortingStrategy}>
                <TableRow>
                  {selection && (
                    <TableSelectionCell className={styles.select} checked={allSelected ? true : someSelected ? 'mixed' : false}
                      onClick={() => selection.onChange(allSelected ? new Set() : new Set(ids))}
                      checkboxIndicator={{ 'aria-label': t('table.selectAll') }} />
                  )}
                  {visible.map((c, i) => (
                    <HeaderCell key={c.id} column={c} index={i} count={visible.length} width={widths[c.id] ?? c.width}
                      sortDirection={sort?.column === c.id ? sort.direction : undefined}
                      onSort={c.sortValue ? () => setSort((s) => ({ column: c.id, direction: s?.column === c.id && s.direction === 'ascending' ? 'descending' : 'ascending' })) : undefined}
                      onResize={(w) => saveColumns(visible.map((v) => v.id), { ...widths, [c.id]: w })}
                      onMove={(to) => moveColumn(i, to)} />
                  ))}
                  {rowActions && <TableHeaderCell className={styles.actions}><span className={styles.hidden}>{t('table.actionsColumn')}</span></TableHeaderCell>}
                </TableRow>
              </SortableContext>
            </DndContext>
          </TableHeader>
          <TableBody>
            {virtual ? (
              <>
                {before > 0 && <tr aria-hidden style={{ height: before }}><td colSpan={span} /></tr>}
                {items.map((item) => renderRow(sorted[item.index]!))}
                {after > 0 && <tr aria-hidden style={{ height: after }}><td colSpan={span} /></tr>}
              </>
            ) : sorted.map(renderRow)}
          </TableBody>
        </Table>
        {hasMore && <div ref={sentinel} aria-hidden style={{ height: 1 }} />}
      </div>
      {hasMore && onLoadMore && <Button className={styles.more} onClick={onLoadMore}>{t('table.showMore')}</Button>}
      {error !== undefined && error !== null && <ErrorState error={error} compact {...(onRetry ? { onRetry } : {})} />}
    </div>
  );
}
