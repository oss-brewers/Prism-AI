// The command palette (design 12, section 5.6; L10, section 8): Ctrl K finds any object or action by name. Recent items first, then actions
// and objects by how well they match; each action with its shortcut. It offers only what the person may do: the caller passes the actions
// whose conditions hold. A combobox over a list box, driven by the arrows, Enter and Escape.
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
  /** Objects found for the query: solutions, designs, apps, runs, catalogue items, settings. */
  findObjects: (query: string) => readonly PaletteEntry[];
}

const maxPerGroup = 30;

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

export function CommandPalette({ open, onClose, actions, recent, findObjects }: CommandPaletteProps) {
  const { t } = useTranslation();
  // Kept in focus and never left hidden from assistive technology, as every dialog of Studio (ui/Dialogs.tsx).
  const surface = useDialogFocus(open);
  const styles = useStyles();
  const [query, setQuery] = useState('');
  const [active, setActive] = useState(0);
  const listId = useId();
  const field = useRef<HTMLInputElement | null>(null);
  useEffect(() => {
    if (!open) return undefined;
    const timer = setTimeout(() => field.current?.focus(), 0);
    return () => clearTimeout(timer);
  }, [open]);

  const groups = useMemo(() => {
    const result: { label: string; entries: PaletteEntry[] }[] = [];
    if (query.trim() === '') {
      if (recent.length > 0) result.push({ label: t('palette.recent'), entries: recent.slice(0, 8) });
      result.push({ label: t('palette.actions'), entries: actions.slice(0, maxPerGroup) });
    } else {
      const objects = scored(findObjects(query), query, objectMinimumScore).slice(0, maxPerGroup);
      const matched = scored(actions, query).slice(0, maxPerGroup);
      const objectGroup = { label: t('palette.objects'), entries: objects.map((x) => x.e) };
      const actionGroup = { label: t('palette.actions'), entries: matched.map((x) => x.e) };
      // The group with the better match comes first; on a tie, objects, which are what the person is looking for by name.
      const objectsFirst = (objects[0]?.score ?? -1) >= (matched[0]?.score ?? -1);
      for (const group of objectsFirst ? [objectGroup, actionGroup] : [actionGroup, objectGroup]) if (group.entries.length > 0) result.push(group);
    }
    return result;
  }, [query, actions, recent, findObjects, t]);

  const flat = groups.flatMap((g) => g.entries);
  const current = Math.min(active, Math.max(0, flat.length - 1));
  const optionId = (i: number) => `${listId}-o${i}`;

  const close = () => {
    setQuery('');
    setActive(0);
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
          onChange={(_, d) => { setQuery(d.value); setActive(0); }}
          onKeyDown={(e) => {
            if (e.key === 'ArrowDown') { e.preventDefault(); setActive((current + 1) % Math.max(1, flat.length)); }
            if (e.key === 'ArrowUp') { e.preventDefault(); setActive((current - 1 + flat.length) % Math.max(1, flat.length)); }
            if (e.key === 'Enter') { e.preventDefault(); run(flat[current]); }
          }}
        />
        <ul id={listId} role="listbox" aria-label={t('palette.results')} className={styles.list}>
          {flat.length === 0 && <li role="presentation" className={styles.empty}>{t('palette.nothing', { query })}</li>}
          {groups.map((g) => (
            <li key={g.label} role="presentation">
              <Caption1 className={styles.heading} aria-hidden>{g.label}</Caption1>
              <ul role="group" aria-label={g.label} className={styles.group}>
                {g.entries.map((entry) => {
                  index += 1;
                  const i = index;
                  return (
                    <li key={`${g.label}-${entry.id}`} id={optionId(i)} role="option" aria-selected={i === current}
                      className={mergeClasses(styles.option, i === current && styles.active)}
                      onPointerMove={() => { if (i !== current) setActive(i); }}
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
