// The navigation as a drawer below 768 px (design 12, section 4.1). A module of its own, loaded only on a narrow screen, so that the shell's
// chunk does not carry the drawer for the screens that never show it.
import { DrawerBody, DrawerHeader, DrawerHeaderTitle, OverlayDrawer } from '@fluentui/react-components';
import type { ReactNode } from 'react';

export default function NavDrawer({ open, onOpenChange, title, label, children }: {
  open: boolean; onOpenChange: (open: boolean) => void; title: string; label: string; children: ReactNode;
}) {
  return (
    <OverlayDrawer open={open} onOpenChange={(_, d) => onOpenChange(d.open)} position="start" size="small" aria-label={label}>
      <DrawerHeader><DrawerHeaderTitle>{title}</DrawerHeaderTitle></DrawerHeader>
      <DrawerBody>{children}</DrawerBody>
    </OverlayDrawer>
  );
}
