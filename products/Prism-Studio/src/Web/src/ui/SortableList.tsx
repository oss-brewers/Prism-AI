// Reordering a list by drag (design 12, section 5.7; L10, section 7): a handle on each item; the list opens a gap where the item will land;
// the keyboard lifts with Space, moves with the arrows and drops with Space; Alt+↑/↓ and the item's menu (Move up, Move down) move it
// without dragging. Every move is announced and calls the same onMove(from, to), whose change is the caller's (usually optimistic, with Undo).
import { Button, makeStyles, mergeClasses, tokens, Tooltip } from '@fluentui/react-components';
import {
  closestCenter, DndContext, KeyboardSensor, PointerSensor, useSensor, useSensors, type Announcements, type DragEndEvent,
  type ScreenReaderInstructions,
} from '@dnd-kit/core';
import { SortableContext, sortableKeyboardCoordinates, useSortable, verticalListSortingStrategy } from '@dnd-kit/sortable';
import { CSS } from '@dnd-kit/utilities';
import { ArrowDownRegular, ArrowUpRegular, ReOrderDotsVerticalRegular } from '@fluentui/react-icons';
import type { KeyboardEvent, ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { announce } from '@/lib/announce';
import { ActionMenu, type MenuAction } from './Menus';

const useStyles = makeStyles({
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXS },
  item: {
    display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, padding: tokens.spacingVerticalXS,
    backgroundColor: tokens.colorNeutralBackground1, border: `1px solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusMedium,
  },
  dragging: { boxShadow: tokens.shadow8, zIndex: 1, position: 'relative' },
  handle: { cursor: 'grab', touchAction: 'none' },
  content: { flexGrow: 1, minWidth: 0 },
});

export interface SortableListProps<T> {
  /** The list's accessible name ("Fallback models"). */
  label: string;
  items: readonly T[];
  getId: (item: T) => string;
  /** The item's name in announcements and labels. */
  getLabel: (item: T) => string;
  renderItem: (item: T, index: number) => ReactNode;
  onMove: (from: number, to: number) => void;
  /** More of an item's actions, after Move up and Move down. */
  itemActions?: (item: T, index: number) => MenuAction[];
  disabled?: boolean;
}

function Item({ id, label, index, count, disabled, children, actions, onMove }: {
  id: string; label: string; index: number; count: number; disabled: boolean; children: ReactNode; actions: MenuAction[];
  onMove: (from: number, to: number) => void;
}) {
  const { t } = useTranslation();
  const styles = useStyles();
  const { setNodeRef, setActivatorNodeRef, attributes, listeners, transform, transition, isDragging } = useSortable({ id, disabled });
  const onKeyDown = (e: KeyboardEvent<HTMLLIElement>) => {
    if (!e.altKey || disabled) return;
    if (e.key === 'ArrowUp' && index > 0) { e.preventDefault(); onMove(index, index - 1); }
    if (e.key === 'ArrowDown' && index < count - 1) { e.preventDefault(); onMove(index, index + 1); }
  };
  return (
    <li ref={setNodeRef} className={mergeClasses(styles.item, isDragging && styles.dragging)} onKeyDown={onKeyDown}
      style={{ transform: CSS.Translate.toString(transform), transition }} data-sortable-id={id}>
      <Tooltip content={t('sortable.handle', { name: label })} relationship="label">
        <Button ref={setActivatorNodeRef} appearance="subtle" size="small" className={styles.handle} icon={<ReOrderDotsVerticalRegular />}
          disabled={disabled} {...attributes} {...listeners} />
      </Tooltip>
      <div className={styles.content}>{children}</div>
      <ActionMenu actions={actions} label={t('sortable.actions', { name: label })} />
    </li>
  );
}

export function SortableList<T>({ label, items, getId, getLabel, renderItem, onMove, itemActions, disabled = false }: SortableListProps<T>) {
  const { t } = useTranslation();
  const styles = useStyles();
  const sensors = useSensors(
    useSensor(PointerSensor, { activationConstraint: { distance: 4 } }),
    useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }),
  );
  const ids = items.map(getId);
  const nameOf = (id: string | number) => {
    const item = items.find((i) => getId(i) === String(id));
    return item === undefined ? String(id) : getLabel(item);
  };
  const positionOf = (id: string | number | undefined) => (id === undefined ? 0 : ids.indexOf(String(id)) + 1);

  const announcements: Announcements = {
    onDragStart: ({ active }) => t('sortable.picked', { name: nameOf(active.id), position: positionOf(active.id), count: items.length }),
    onDragOver: ({ active, over }) => (over ? t('sortable.over', { name: nameOf(active.id), position: positionOf(over.id), count: items.length }) : undefined),
    onDragEnd: ({ active, over }) => (over ? t('sortable.moved', { name: nameOf(active.id), position: positionOf(over.id) }) : t('sortable.cancelled', { name: nameOf(active.id) })),
    onDragCancel: ({ active }) => t('sortable.cancelled', { name: nameOf(active.id) }),
  };
  const screenReaderInstructions: ScreenReaderInstructions = { draggable: t('sortable.instructions') };

  const moveBy = (from: number, to: number) => {
    onMove(from, to);
    announce(t('sortable.moved', { name: getLabel(items[from]!), position: to + 1 }));
  };
  const onDragEnd = ({ active, over }: DragEndEvent) => {
    if (!over || active.id === over.id) return;
    onMove(ids.indexOf(String(active.id)), ids.indexOf(String(over.id)));
  };

  return (
    <DndContext sensors={sensors} collisionDetection={closestCenter} onDragEnd={onDragEnd} accessibility={{ announcements, screenReaderInstructions }}>
      <SortableContext items={ids} strategy={verticalListSortingStrategy}>
        <ul className={styles.list} aria-label={label}>
          {items.map((item, index) => {
            const name = getLabel(item);
            const actions: MenuAction[] = [
              { id: 'up', label: t('sortable.moveUp'), icon: <ArrowUpRegular />, shortcut: t('sortable.moveUpKeys'), disabled: disabled || index === 0, onSelect: () => moveBy(index, index - 1) },
              { id: 'down', label: t('sortable.moveDown'), icon: <ArrowDownRegular />, shortcut: t('sortable.moveDownKeys'), disabled: disabled || index === items.length - 1, onSelect: () => moveBy(index, index + 1) },
              ...(itemActions?.(item, index) ?? []),
            ];
            return (
              <Item key={ids[index]} id={ids[index]!} label={name} index={index} count={items.length} disabled={disabled} actions={actions} onMove={moveBy}>
                {renderItem(item, index)}
              </Item>
            );
          })}
        </ul>
      </SortableContext>
    </DndContext>
  );
}
