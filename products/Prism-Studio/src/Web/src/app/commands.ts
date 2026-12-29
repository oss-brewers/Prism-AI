// The application's side of the command registry (L10, section 8): the registry itself is lib/commands.ts; here, the palette's and the
// shortcuts dialog's open state.
import { create } from 'zustand';

export { availableCommands, useCommand, useCommandRegistry, useCommands, useShortcutBindings, type Command, type CommandGroup } from '@/lib/commands';

/** The palette's and the shortcuts dialog's state: the one store for the palette that L10, section 1, allows. */
interface PaletteState {
  palette: boolean;
  shortcuts: boolean;
  setPalette(open: boolean): void;
  setShortcuts(open: boolean): void;
}

export const usePaletteState = create<PaletteState>()((set) => ({
  palette: false,
  shortcuts: false,
  setPalette: (palette) => set({ palette }),
  setShortcuts: (shortcuts) => set({ shortcuts }),
}));
