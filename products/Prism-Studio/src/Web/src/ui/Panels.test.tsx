import { fireEvent, screen } from '@testing-library/react';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { usePreferences } from '@/lib/preferences';
import { expectAccessible } from '@/test/a11y';
import { setViewport } from '@/test/media';
import { renderUi } from '@/test/render';
import { Page } from './Page';
import { Button } from './primitives';
import { ResizeHandle } from './ResizeHandle';
import { panelBounds, SidePanel } from './SidePanel';
import { SplitView } from './SplitView';

function WithPanel() {
  const [open, setOpen] = useState(true);
  return (
    <>
      <Button onClick={() => setOpen(true)}>Open</Button>
      <SidePanel open={open} title="support-chat" onClose={() => setOpen(false)} fullPage="/w/default/apps/support-chat" sizeKey="apps">
        <p>Details of the app</p>
      </SidePanel>
    </>
  );
}

describe('SidePanel', () => {
  it('sits beside the content from 1024 px as a named region, resizes within its bounds and closes with Escape', async () => {
    const { user, router } = renderUi(<WithPanel />);
    const panel = screen.getByRole('complementary', { name: 'support-chat' });
    expect(panel).toHaveTextContent('Details of the app');
    await expectAccessible();
    const handle = screen.getByRole('separator', { name: 'Resize the side panel' });
    expect(handle).toHaveAttribute('aria-valuenow', String(panelBounds.initial));
    handle.focus();
    await user.keyboard('{ArrowLeft}');
    expect(usePreferences.getState().panelSizes.apps).toBe(panelBounds.initial + 16);
    await user.keyboard('{End}');
    expect(usePreferences.getState().panelSizes.apps).toBe(panelBounds.max);
    fireEvent.doubleClick(handle);
    expect(usePreferences.getState().panelSizes.apps).toBe(panelBounds.initial);
    await user.click(screen.getByRole('link', { name: 'Open the full page' }));
    expect(router.state.location.pathname).toBe('/w/default/apps/support-chat');
  });

  it('closes with Escape', async () => {
    const { user } = renderUi(<WithPanel />);
    screen.getByRole('separator').focus();
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('complementary')).not.toBeInTheDocument();
  });

  it('covers the content below 1024 px', async () => {
    setViewport({ width: 900 });
    renderUi(<WithPanel />);
    expect(await screen.findByRole('dialog', { name: 'support-chat' })).toBeInTheDocument();
  });
});

describe('ResizeHandle', () => {
  it('resizes by dragging, from either side', () => {
    const onChange = vi.fn();
    renderUi(<ResizeHandle label="Resize" value={300} min={200} max={600} defaultValue={300} direction="grow" onChange={onChange} />);
    const handle = screen.getByRole('separator', { name: 'Resize' });
    fireEvent.pointerDown(handle, { button: 0, clientX: 100, pointerId: 1 });
    fireEvent.pointerMove(handle, { clientX: 150, pointerId: 1 });
    expect(onChange).toHaveBeenLastCalledWith(350);
    fireEvent.pointerMove(handle, { clientX: 1000, pointerId: 1 });
    expect(onChange).toHaveBeenLastCalledWith(600);
    fireEvent.pointerUp(handle, { pointerId: 1 });
  });
});

describe('SplitView', () => {
  it('shows list and detail side by side, and the detail alone on a narrow screen', () => {
    const { unmount } = renderUi(<SplitView sizeKey="runs" list={<p>List</p>} detail={<p>Detail</p>} />);
    expect(screen.getByText('List')).toBeInTheDocument();
    expect(screen.getByText('Detail')).toBeInTheDocument();
    unmount();
    setViewport({ width: 800 });
    renderUi(<SplitView sizeKey="runs" list={<p>List</p>} detail={<p>Detail</p>} />);
    expect(screen.queryByText('List')).not.toBeInTheDocument();
  });
});

describe('Page', () => {
  it('has one h1, a breadcrumb, one primary action, the rest in overflow, and names the tab', async () => {
    const more = vi.fn();
    const { user, router } = renderUi(
      <Page title="triage-agent" breadcrumbs={[{ label: 'Solutions', to: '/w/default/solutions' }, { label: 'Support', to: '/w/default/solutions/support' }]}
        primary={<Button appearance="primary">Publish</Button>} more={[{ id: 'export', label: 'Export', onSelect: more }]}>
        <p>Canvas</p>
      </Page>,
    );
    expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1);
    expect(document.title).toBe('triage-agent · Prism AI Studio');
    await expectAccessible();
    await user.click(screen.getByRole('button', { name: 'More actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Export' }));
    expect(more).toHaveBeenCalled();
    await user.click(screen.getByRole('link', { name: 'Support' }));
    expect(router.state.location.pathname).toBe('/w/default/solutions/support');
  });
});
