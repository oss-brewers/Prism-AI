// An object's actions (design 12, section 5.8): the overflow button, a right-click, Shift+F10 and the context-menu key all open the same menu.
// An action the person cannot take is shown disabled with the reason (section 3).
import { Button, Menu, MenuItem, MenuList, MenuPopover, MenuTrigger, Tooltip, type PositioningVirtualElement } from '@fluentui/react-components';
import { MoreHorizontalRegular } from '@fluentui/react-icons';
import { useEffect, useState, type KeyboardEvent, type MouseEvent, type ReactElement, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';

export interface MenuAction {
  id: string;
  label: string;
  icon?: ReactNode;
  onSelect: () => void;
  disabled?: boolean;
  /** Why it is disabled ("Only an administrator can …"). */
  disabledReason?: string;
  danger?: boolean;
  /** The shortcut, as the shortcuts dialog shows it. */
  shortcut?: string;
}

/**
 * Runs a menu's action once the menu has closed. While a menu is open, Fluent's focus manager hides everything outside it from assistive
 * technology; a dialog the action opens at once is made inside that hold and stays hidden from screen readers after the menu closes.
 */
export function afterMenuCloses(action: () => void): () => void {
  return () => { setTimeout(action, 0); };
}

function Items({ actions }: { actions: readonly MenuAction[] }) {
  return (
    <MenuList>
      {actions.map((a) => {
        const item = (
          <MenuItem key={a.id} icon={(a.icon as ReactElement | undefined) ?? null} disabled={a.disabled ?? false} onClick={afterMenuCloses(a.onSelect)}
            secondaryContent={a.shortcut ?? null} data-danger={a.danger || undefined}>
            {a.label}
          </MenuItem>
        );
        return a.disabled && a.disabledReason !== undefined
          ? <Tooltip key={a.id} content={a.disabledReason} relationship="description" positioning="after">{item}</Tooltip>
          : item;
      })}
    </MenuList>
  );
}

/** The overflow button at a row's or a card's end. */
export function ActionMenu({ actions, label }: { actions: readonly MenuAction[]; /** "Actions for support-chat". */ label?: string }) {
  const { t } = useTranslation();
  if (actions.length === 0) return null;
  return (
    <Menu>
      <MenuTrigger disableButtonEnhancement>
        <Tooltip content={label ?? t('common.moreActions')} relationship="label">
          <Button appearance="subtle" icon={<MoreHorizontalRegular />} />
        </Tooltip>
      </MenuTrigger>
      <MenuPopover>
        <Items actions={actions} />
      </MenuPopover>
    </Menu>
  );
}

export interface ContextTargetProps {
  onContextMenu: (event: MouseEvent<HTMLElement>) => void;
  onKeyDown: (event: KeyboardEvent<HTMLElement>) => void;
}

function pointAt(x: number, y: number): PositioningVirtualElement {
  return { getBoundingClientRect: () => ({ x, y, top: y, left: x, bottom: y, right: x, width: 0, height: 0 }) };
}

/** Wraps a target: its right-click and Shift+F10 open the actions at the pointer or at the target. */
export function ContextMenu({ actions, children }: { actions: readonly MenuAction[]; children: (target: ContextTargetProps) => ReactNode }) {
  const [at, setAt] = useState<PositioningVirtualElement | HTMLElement | null>(null);
  // Escape closes the menu wherever focus is: a right-click does not move focus into it.
  useEffect(() => {
    if (at === null) return undefined;
    const onKey = (e: globalThis.KeyboardEvent) => { if (e.key === 'Escape') setAt(null); };
    document.addEventListener('keydown', onKey);
    return () => document.removeEventListener('keydown', onKey);
  }, [at]);
  const target: ContextTargetProps = {
    onContextMenu: (event) => {
      if (actions.length === 0) return;
      event.preventDefault();
      setAt(pointAt(event.clientX, event.clientY));
    },
    onKeyDown: (event) => {
      if (actions.length === 0) return;
      if ((event.shiftKey && event.key === 'F10') || event.key === 'ContextMenu') {
        event.preventDefault();
        setAt(event.currentTarget);
      }
    },
  };
  return (
    <>
      {children(target)}
      <Menu open={at !== null} onOpenChange={(_, d) => { if (!d.open) setAt(null); }} {...(at === null ? {} : { positioning: { target: at } })}>
        <MenuPopover>
          <Items actions={actions} />
        </MenuPopover>
      </Menu>
    </>
  );
}
