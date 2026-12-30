// The command palette (design 12, section 5.6; L10, section 8): Ctrl K finds any object or action by name. Recent items first, then actions
// and objects by how well they match; each action with its shortcut. It offers only what the person may do: the caller passes the actions
// whose conditions hold. A combobox over a list box, driven by the arrows, Enter and Escape. Objects come from what the client already
// holds, at once, and from the caller's search when the query rests: its results join the objects after those already shown, so that
// nothing the person is about to choose moves, and when it fails what the client holds is all there is.
import { Caption1, Dialog, DialogSurface, Input, makeStyles, mergeClasses, Text, tokens } from '@fluentui/react-components';
import { SearchRegular } from '@fluentui/react-icons';
import { useEffect, useId, useMemo, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { matchScore } from '@/lib/match';
import { useDialogFocus } from './Dialogs';
import { formatShortcut } from './shortcuts';

export interface PaletteEntry {
  id: string;
  title: string;
  subtitle?: string;
  keywords?: readonly string[];
  shortcut?: string;
  icon?: ReactNode;
  run: () => void;
}

export interface CommandPaletteProps {
  open: boolean;
  onClose: () => void;
  actions: readonly PaletteEntry[];
  recent: readonly PaletteEntry[];
  /** Objects found for the query among what the client already holds: shown at once, ranked here. */
  findObjects: (query: string) => readonly PaletteEntry[];
  /** The server's search: asked when the query has rested for a moment, its signal aborted when the query changes. What it finds is listed
   *  in its own order after the objects above; a rejection leaves those as they are. `pending` is said while nothing else is listed yet. */
  search?: { find: (query: string, signal: AbortSignal) => Promise<readonly PaletteEntry[]>; pending: string } | undefined;
}

const maxPerGroup = 30;

/** How long the query rests before the search is asked. */
export const searchDelayMs = 200;

const useStyles = makeStyles({
  surface: { padding: 0, maxWidth: '640px', width: 'calc(100vw - 32px)', alignSelf: 'flex-start', marginBlockStart: '10vh' },
  input: { width: '100%', borderRadius: 0, borderBottom: `1px solid ${tokens.colorNeutralStroke2}` },
  list: { listStyleType: 'none', margin: 0, padding: tokens.spacingVerticalXS, maxHeight: '60vh', overflowY: 'auto' },
  // A group inside the scrolling list does not scroll itself: one scrolling region, driven by the active option.
  group: { listStyleType: 'none', margin: 0, padding: 0 },
  heading: { display: 'block', padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM} ${tokens.spacingVerticalXXS}`, color: tokens.colorNeutralForeground3 },
  option: {
    display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    borderRadius: tokens.borderRadiusMedium, cursor: 'pointer', minHeight: '24px',
  },
  active: { backgroundColor: tokens.colorNeutralBackground1Selected, outline: `2px solid ${tokens.colorStrokeFocus2}`, outlineOffset: '-2px' },
  grow: { flexGrow: 1, minWidth: 0, display: 'grid' },
  shortcut: { color: tokens.colorNeutralForeground3, fontFamily: tokens.fontFamilyMonospace },
  empty: { padding: tokens.spacingHorizontalL, color: tokens.colorNeutralForeground3 },
});

/** An object found only by letters in order (a word of its description) is noise among many objects: it must match at least within a word. */
export const objectMinimumScore = 60;

function scored(entries: readonly PaletteEntry[], query: string, minimum = 0): { e: PaletteEntry; score: number }[] {
  return entries
    .map((e) => ({ e, score: matchScore(query, e.title, ...(e.keywords ?? []), e.subtitle ?? '') }))
    .filter((x): x is { e: PaletteEntry; score: number } => x.score !== null && x.score >= minimum)
    .sort((a, b) => b.score - a.score);
}

export function CommandPalette({ open, onClose, actions, recent, findObjects, search }: CommandPaletteProps) {
  const { t } = useTranslation();
  // Kept in focus and never left hidden from assistive technology, as every dialog of Studio (ui/Dialogs.tsx).
  const surface = useDialogFocus(open);
  const styles = useStyles();
  const [query, setQuery] = useState('');
  // The active option by its key, not its place: it stays the person's choice when the search's results join the list.
  const [active, setActive] = useState<string | null>(null);
  const [remote, setRemote] = useState<{ query: string; entries: readonly PaletteEntry[] } | null>(null);
  const listId = useId();
  const field = useRef<HTMLInputElement | null>(null);
  useEffect(() => {
    if (!open) return undefined;
    const timer = setTimeout(() => field.current?.focus(), 0);
    return () => clearTimeout(timer);
  }, [open]);

  const text = query.trim();
  const find = search?.find;
  useEffect(() => {
    if (find === undefined || text === '') return undefined;
    const controller = new AbortController();
    const timer = setTimeout(() => {
      find(text, controller.signal).then(
        (entries) => { if (!controller.signal.aborted) setRemote({ query: text, entries }); },
        // The search failed, or the server has none: what the client holds is all there is for this query.
        () => { if (!controller.signal.aborted) setRemote({ query: text, entries: [] }); },
      );
    }, searchDelayMs);
    return () => { clearTimeout(timer); controller.abort(); };
  }, [find, text]);
  // The answer for the query as it stands; an earlier query's answer is not shown under a later one.
  const answer = find !== undefined && remote?.query === text ? remote.entries : null;
  const searching = find !== undefined && text !== '' && answer === null;

  const groups = useMemo(() => {
    const result: { label: string; entries: PaletteEntry[] }[] = [];
    if (query.trim() === '') {
      if (recent.length > 0) result.push({ label: t('palette.recent'), entries: recent.slice(0, 8) });
      result.push({ label: t('palette.actions'), entries: actions.slice(0, maxPerGroup) });
    } else {
      const objects = scored(findObjects(query), query, objectMinimumScore).slice(0, maxPerGroup);
      const matched = scored(actions, query).slice(0, maxPerGroup);
      // The search's results after the objects already shown, in the server's order, each once.
      const held = new Set(objects.map((x) => x.e.id));
      const more = (answer ?? []).filter((e) => !held.has(e.id) && held.add(e.id));
      const objectGroup = { label: t('palette.objects'), entries: [...objects.map((x) => x.e), ...more].slice(0, maxPerGroup) };
      const actionGroup = { label: t('palette.actions'), entries: matched.map((x) => x.e) };
      // The group with the better match comes first; on a tie, objects, which are what the person is looking for by name.
      const objectsFirst = (objects[0]?.score ?? -1) >= (matched[0]?.score ?? -1);
      for (const group of objectsFirst ? [objectGroup, actionGroup] : [actionGroup, objectGroup]) if (group.entries.length > 0) result.push(group);
    }
    return result;
  }, [query, actions, recent, findObjects, answer, t]);

  const flat = groups.flatMap((g) => g.entries.map((entry) => ({ key: `${g.label}-${entry.id}`, entry })));
  const current = Math.max(0, flat.findIndex((f) => f.key === active));
  const optionId = (i: number) => `${listId}-o${i}`;
  const move = (by: number) => setActive(flat[(current + by + flat.length) % Math.max(1, flat.length)]?.key ?? null);

  const close = () => {
    setQuery('');
    setActive(null);
    onClose();
  };
  const run = (entry: PaletteEntry | undefined) => {
    if (!entry) return;
    close();
    entry.run();
  };

  let index = -1;
  return (
    <Dialog open={open} onOpenChange={(_, d) => { if (!d.open) close(); }}>
      <DialogSurface ref={surface} className={styles.surface} aria-label={t('palette.title')}>
        <Input
          ref={(el: HTMLInputElement | null) => { field.current = el; }}
          className={styles.input}
          appearance="underline"
          contentBefore={<SearchRegular aria-hidden />}
          value={query}
          placeholder={t('palette.placeholder')}
          role="combobox"
          aria-label={t('palette.title')}
          aria-expanded
          aria-controls={listId}
          aria-autocomplete="list"
          aria-activedescendant={flat.length > 0 ? optionId(current) : undefined}
          onChange={(_, d) => { setQuery(d.value); setActive(null); }}
          onKeyDown={(e) => {
            if (e.key === 'ArrowDown') { e.preventDefault(); move(1); }
            if (e.key === 'ArrowUp') { e.preventDefault(); move(-1); }
            if (e.key === 'Enter') { e.preventDefault(); run(flat[current]?.entry); }
          }}
        />
        <ul id={listId} role="listbox" aria-label={t('palette.results')} aria-busy={searching} className={styles.list}>
          {flat.length === 0 && <li role="presentation" className={styles.empty}>{searching ? search?.pending : t('palette.nothing', { query })}</li>}
          {groups.map((g) => (
            <li key={g.label} role="presentation">
              <Caption1 className={styles.heading} aria-hidden>{g.label}</Caption1>
              <ul role="group" aria-label={g.label} className={styles.group}>
                {g.entries.map((entry) => {
                  index += 1;
                  const i = index;
                  const key = `${g.label}-${entry.id}`;
                  return (
                    <li key={key} id={optionId(i)} role="option" aria-selected={i === current}
                      className={mergeClasses(styles.option, i === current && styles.active)}
                      onPointerMove={() => { if (i !== current) setActive(key); }}
                      onClick={() => run(entry)}>
                      {entry.icon}
                      <span className={styles.grow}>
                        <Text truncate wrap={false}>{entry.title}</Text>
                        {entry.subtitle !== undefined && <Caption1 truncate wrap={false}>{entry.subtitle}</Caption1>}
                      </span>
                      {entry.shortcut !== undefined && <Caption1 className={styles.shortcut}>{formatShortcut(entry.shortcut)}</Caption1>}
                    </li>
                  );
                })}
              </ul>
            </li>
          ))}
        </ul>
      </DialogSurface>
    </Dialog>
  );
}
