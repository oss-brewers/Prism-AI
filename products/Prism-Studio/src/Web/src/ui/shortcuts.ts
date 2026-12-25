// A shortcut as the person reads it. Bindings are written as tinykeys writes them (`$mod+k`, `g h`, `[Shift]+?`); the shortcuts dialog and
// the palette show them as "Ctrl K", "G then H" and "?".
import i18next from 'i18next';

export function isApple(): boolean {
  return typeof navigator !== 'undefined' && /Mac|iPhone|iPad/.test(navigator.platform || navigator.userAgent);
}

const names: Record<string, string> = { ArrowUp: '↑', ArrowDown: '↓', ArrowLeft: '←', ArrowRight: '→', Escape: 'Esc', Enter: 'Enter' };

function press(text: string): string {
  return text.split(/(?<=\w|\])\+/).filter((part) => !/^\[.*\]$/.test(part)).map((part) => {
    if (part === '$mod') return isApple() ? '⌘' : 'Ctrl';
    if (part === 'Alt') return isApple() ? '⌥' : 'Alt';
    if (part === 'Shift') return isApple() ? '⇧' : 'Shift';
    return names[part] ?? (part.length === 1 ? part.toUpperCase() : part);
  }).join(' ');
}

export function formatShortcut(binding: string): string {
  const presses = binding.trim().split(' ').map(press);
  return presses.length === 1 ? presses[0]! : presses.join(` ${i18next.t('shortcuts.then')} `);
}
