import { act, fireEvent, screen, within } from '@testing-library/react';
import { useState } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { announced } from '@/lib/announce';
import { expectAccessible } from '@/test/a11y';
import { renderUi } from '@/test/render';
import { SortableList } from './SortableList';

// jsdom lays nothing out: each item gets a 40 px band so that dnd-kit can measure where a drag is.
const itemHeight = 40;
function layOut(): void {
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function rect(this: HTMLElement) {
    const li = this.closest('li[data-sortable-id]');
    const items = Array.from(document.querySelectorAll('li[data-sortable-id]'));
    const index = li ? items.indexOf(li) : 0;
    const top = index * itemHeight;
    return { x: 0, y: top, top, left: 0, right: 300, bottom: top + itemHeight - 4, width: 300, height: itemHeight - 4, toJSON: () => ({}) } as DOMRect;
  });
}

function Fallbacks({ onMove }: { onMove?: (from: number, to: number) => void }) {
  const [items, setItems] = useState(['gpt-5', 'claude-sonnet', 'local-llama']);
  return (
    <SortableList label="Fallback models" items={items} getId={(i) => i} getLabel={(i) => i} renderItem={(i) => <span>{i}</span>}
      onMove={(from, to) => {
        onMove?.(from, to);
        setItems((list) => {
          const next = [...list];
          const [moved] = next.splice(from, 1);
          next.splice(to, 0, moved!);
          return next;
        });
      }} />
  );
}

const order = () => within(screen.getByRole('list', { name: 'Fallback models' })).getAllByRole('listitem').map((li) => li.textContent?.replace(/\s+/g, ''));

describe('SortableList', () => {
  beforeEach(layOut);
  afterEach(() => vi.restoreAllMocks());

  it('is named, with a handle and a menu on each item', async () => {
    renderUi(<Fallbacks />);
    expect(screen.getByRole('button', { name: 'Reorder claude-sonnet' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Actions for claude-sonnet' })).toBeInTheDocument();
    await expectAccessible();
  });

  it('moves with Alt and the arrows, announcing the new position', async () => {
    const { user } = renderUi(<Fallbacks />);
    screen.getByRole('button', { name: 'Actions for local-llama' }).focus();
    await user.keyboard('{Alt>}{ArrowUp}{/Alt}');
    expect(order()).toEqual(['gpt-5', 'local-llama', 'claude-sonnet']);
    await vi.waitFor(() => expect(announced()).toBe('Moved local-llama to position 2.'));
  });

  it('moves from the item\'s menu, with Move up disabled at the top', async () => {
    const { user } = renderUi(<Fallbacks />);
    await user.click(screen.getByRole('button', { name: 'Actions for gpt-5' }));
    expect(await screen.findByRole('menuitem', { name: /Move up/ })).toHaveAttribute('aria-disabled', 'true');
    await user.click(screen.getByRole('menuitem', { name: /Move down/ }));
    expect(order()).toEqual(['claude-sonnet', 'gpt-5', 'local-llama']);
  });

  it('moves by keyboard drag: Space lifts, an arrow moves, Space drops', async () => {
    const onMove = vi.fn();
    const { user } = renderUi(<Fallbacks onMove={onMove} />);
    screen.getByRole('button', { name: 'Reorder gpt-5' }).focus();
    await user.keyboard(' ');
    await act(async () => { await new Promise((r) => setTimeout(r, 0)); });
    await user.keyboard('{ArrowDown}');
    await act(async () => { await new Promise((r) => setTimeout(r, 0)); });
    await user.keyboard(' ');
    expect(onMove).toHaveBeenCalledWith(0, 1);
    expect(order()).toEqual(['claude-sonnet', 'gpt-5', 'local-llama']);
  });

  it('moves by pointer drag', async () => {
    const onMove = vi.fn();
    renderUi(<Fallbacks onMove={onMove} />);
    const handle = screen.getByRole('button', { name: 'Reorder local-llama' });
    fireEvent.pointerDown(handle, { button: 0, isPrimary: true, clientX: 10, clientY: 90, pointerId: 1 });
    fireEvent.pointerMove(document, { clientX: 10, clientY: 60, pointerId: 1 });
    fireEvent.pointerMove(document, { clientX: 10, clientY: 10, pointerId: 1 });
    await act(async () => { await new Promise((r) => setTimeout(r, 0)); });
    fireEvent.pointerUp(document, { clientX: 10, clientY: 10, pointerId: 1 });
    expect(onMove).toHaveBeenCalledWith(2, 0);
    expect(order()).toEqual(['local-llama', 'gpt-5', 'claude-sonnet']);
  });
});
