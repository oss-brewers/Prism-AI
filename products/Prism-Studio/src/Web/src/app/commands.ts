// The command registry (L10, section 8): a screen registers its commands while it is mounted; global ones (navigation, create, switch
// workspace, theme) are always there. The palette lists the commands whose conditions hold, and tinykeys binds their shortcuts from the same
// registry, so that `?` shows exactly what works on the screen. A shortcut is ignored while focus is in a text field, except those that
// declare otherwise (the palette's, Escape).
import { useEffect, useLayoutEffect, useRef, type ReactNode } from 'react';
import { createKeybindingsHandler, type KeybindingsMap } from 'tinykeys';
import { create } from 'zustand';

export type CommandGroup = 'navigation' | 'create' | 'workspace' | 'view' | 'screen' | 'help';

export interface Command {
  id: string;
  title: string;
  keywords?: readonly string[];
  /** As tinykeys writes it: `$mod+k`, `g h`, `[Shift]+?`. */
  shortcut?: string;
  group?: CommandGroup;
  icon?: ReactNode;
  /** Permission, capability or context: false hides the command from the palette and disables its shortcut. */
  when?: () => boolean;
  run: () => void;
  /** Listed in the palette (default true); a shortcut-only command says false. */
  palette?: boolean;
  /** Works with focus in a text field. */
  allowInInput?: boolean;
}

type Getter = () => Command | null;

interface Registry {
  commands: ReadonlyMap<string, Getter>;
  version: number;
  register(id: string, get: Getter): () => void;
}

export const useCommandRegistry = create<Registry>()((set) => ({
  commands: new Map(),
  version: 0,
  register: (id, get) => {
    set((s) => ({ commands: new Map(s.commands).set(id, get), version: s.version + 1 }));
    return () => set((s) => {
      if (s.commands.get(id) !== get) return s;
      const next = new Map(s.commands);
      next.delete(id);
      return { commands: next, version: s.version + 1 };
    });
  },
}));

/** Registers a command while the calling component is mounted; the latest definition is used each time it runs. */
export function useCommand(command: Command | null): void {
  const latest = useRef(command);
  useLayoutEffect(() => {
    latest.current = command;
  });
  const id = command?.id ?? null;
  useEffect(() => {
    if (id === null) return undefined;
    return useCommandRegistry.getState().register(id, () => latest.current);
  }, [id]);
}

export function useCommands(commands: readonly Command[]): void {
  const latest = useRef(commands);
  useLayoutEffect(() => {
    latest.current = commands;
  });
  const ids = commands.map((c) => c.id).join('\n');
  useEffect(() => {
    const unregister = ids.split('\n').filter(Boolean).map((id) =>
      useCommandRegistry.getState().register(id, () => latest.current.find((c) => c.id === id) ?? null));
    return () => unregister.forEach((u) => u());
  }, [ids]);
}

function available(c: Command | null): c is Command {
  return c !== null && (c.when === undefined || c.when());
}

/** The commands that can run now. */
export function availableCommands(): Command[] {
  return [...useCommandRegistry.getState().commands.values()].map((get) => get()).filter(available);
}

/**
 * Binds every registered shortcut; rebinds when the registry changes. After a shortcut fires, the sequence state starts afresh: tinykeys stops
 * looking at the other bindings once one fires, so their half-typed sequences would otherwise go stale and swallow the next "g i" typed
 * within a second of "g b".
 */
export function useShortcutBindings(): void {
  const version = useCommandRegistry((s) => s.version);
  useEffect(() => {
    const quiet: KeybindingsMap = {};
    const anywhere: KeybindingsMap = {};
    let fired = false;
    for (const get of useCommandRegistry.getState().commands.values()) {
      const command = get();
      if (command?.shortcut === undefined) continue;
      const handler = (event: KeyboardEvent) => {
        const current = get();
        if (!available(current)) return;
        event.preventDefault();
        fired = true;
        current.run();
      };
      (command.allowInInput ? anywhere : quiet)[command.shortcut] = handler;
    }
    const make = () => ({
      quiet: createKeybindingsHandler(quiet),
      anywhere: createKeybindingsHandler(anywhere, { ignore: (event) => event.repeat }),
    });
    let handlers = make();
    const onKeyDown = (event: Event) => {
      fired = false;
      handlers.anywhere(event);
      if (!fired) handlers.quiet(event);
      if (fired) handlers = make();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [version]);
}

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
