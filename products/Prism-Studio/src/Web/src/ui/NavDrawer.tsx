// The navigation as a drawer below 768 px (design 12, section 4.1). A module of its own, loaded only on a narrow screen, so that the shell's
// chunk does not carry the drawer for the screens that never show it.
import { DrawerBody, DrawerHeader, DrawerHeaderTitle, OverlayDrawer } from '@fluentui/react-components';
import type { ReactNode } from 'react';
import { useDialogFocus } from './Dialogs';

export default function NavDrawer({ open, onOpenChange, title, label, children }: {
  open: boolean; onOpenChange: (open: boolean) => void; title: string; label: string; children: ReactNode;
}) {
  // A modal like the dialogs: Fluent's focus manager can leave it aria-hidden, as it did the dialogs (T13.3).
  const surface = useDialogFocus(open);
  return (
    <OverlayDrawer ref={surface} open={open} onOpenChange={(_, d) => onOpenChange(d.open)} position="start" size="small" aria-label={label}>
      <DrawerHeader><DrawerHeaderTitle>{title}</DrawerHeaderTitle></DrawerHeader>
      <DrawerBody>{children}</DrawerBody>
    </OverlayDrawer>
  );
}
