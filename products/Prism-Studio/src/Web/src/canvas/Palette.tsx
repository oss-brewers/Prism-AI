// The palette (design 12, section 6.4; STU-CNV-3): the catalogue's types for this kind, grouped and searched, recently used first. An entry
// that cannot be used says why: the workspace withholds it, a capability is missing, or the kind allows one and it is placed. An entry is
// dragged to the canvas (L10, section 7) or added with Enter at the focused place.
import { useState, type DragEvent, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import type { NodeDescriptor } from '@/api/pending';
import { readJson, writeJson } from '@/lib/storage';
import { matchScore } from '@/lib/match';
import { Caption1, Input, makeStyles, mergeClasses, Text, tokens, Tooltip } from '@/ui/primitives';
import { SearchRegular } from '@fluentui/react-icons';
import { exhaustedTypes } from './catalogue';
import { useCanvas } from './store';

export const nodeTypeFormat = 'application/x-prism-node-type';
const recentKey = 'prism.studio.recentNodeTypes';

const useStyles = makeStyles({
  root: { display: 'grid', gridTemplateRows: 'auto 1fr', gap: tokens.spacingVerticalS, height: '100%', minHeight: 0, padding: tokens.spacingHorizontalS },
  groups: { overflowY: 'auto', display: 'grid', alignContent: 'start', gap: tokens.spacingVerticalM },
  group: { display: 'grid', gap: tokens.spacingVerticalXXS },
  heading: { color: tokens.colorNeutralForeground3, paddingInline: tokens.spacingHorizontalXS },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXXS },
  entry: {
    display: 'grid', padding: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalS}`, borderRadius: tokens.borderRadiusMedium, cursor: 'grab',
    border: `1px solid ${tokens.colorNeutralStroke2}`, backgroundColor: tokens.colorNeutralBackground1,
    ':hover': { backgroundColor: tokens.colorNeutralBackground1Hover },
    ':focus-visible': { outline: `2px solid ${tokens.colorStrokeFocus2}` },
  },
  disabled: { cursor: 'not-allowed', opacity: 0.6 },
  muted: { color: tokens.colorNeutralForeground3 },
});

export interface PaletteProps {
  categories: readonly { id: string; name: string }[];
  /** Adds a type at the focused place; returns false when it could not be placed. */
  onAdd: (typeId: string) => void;
}

export function rememberType(typeId: string): void {
  const recent = readJson<string[]>('local', recentKey) ?? [];
  writeJson('local', recentKey, [typeId, ...recent.filter((t) => t !== typeId)].slice(0, 5));
}

export function Palette({ categories, onAdd }: PaletteProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const catalogue = useCanvas((s) => s.catalogue);
  const nodes = useCanvas((s) => s.nodes);
  const readOnly = useCanvas((s) => s.readOnly);
  const [query, setQuery] = useState('');
  const exhausted = exhaustedTypes(catalogue, nodes.map((n) => n.data.node));
  const recent = (readJson<string[]>('local', recentKey) ?? []).filter((id) => catalogue.has(id));

  const reasonOf = (d: NodeDescriptor): string | null => {
    if (readOnly !== false) return t('canvas.palette.readOnly');
    if (!d.enabled) return d.disabledReason ?? t('canvas.palette.withheld');
    if (exhausted.has(d.typeId)) return t('canvas.palette.onlyOne', { name: d.displayName });
    return null;
  };
  const all = [...catalogue.values()].filter((d) => matchScore(query, d.displayName, d.description, d.category) !== null);
  const groups = [
    ...(query === '' && recent.length > 0 ? [{ id: 'recent', name: t('canvas.palette.recent'), items: recent.map((id) => catalogue.get(id)!) }] : []),
    ...categories.map((c) => ({ id: c.id, name: c.name, items: all.filter((d) => d.category === c.id) })),
    { id: 'other', name: t('canvas.palette.other'), items: all.filter((d) => !categories.some((c) => c.id === d.category)) },
  ].filter((g) => g.items.length > 0);

  const add = (d: NodeDescriptor) => {
    if (reasonOf(d) !== null) return;
    rememberType(d.typeId);
    onAdd(d.typeId);
  };

  return (
    <nav className={styles.root} aria-label={t('canvas.palette.title')}>
      <Input value={query} onChange={(_, d) => setQuery(d.value)} contentBefore={<SearchRegular aria-hidden />} aria-label={t('canvas.palette.search')} placeholder={t('canvas.palette.search')} />
      <div className={styles.groups}>
        {groups.length === 0 && <Text className={styles.muted}>{t('canvas.palette.nothing')}</Text>}
        {groups.map((g) => (
          <section key={g.id} className={styles.group} aria-label={g.name}>
            <Caption1 className={styles.heading}>{g.name}</Caption1>
            <ul className={styles.list}>
              {g.items.map((d) => {
                const reason = reasonOf(d);
                const entry = (
                  <li
                    key={`${g.id}-${d.typeId}`}
                    tabIndex={0}
                    role="button"
                    aria-disabled={reason !== null}
                    aria-label={t('canvas.palette.add', { name: d.displayName })}
                    aria-description={reason ?? d.description}
                    className={mergeClasses(styles.entry, reason !== null && styles.disabled)}
                    draggable={reason === null}
                    data-type-id={d.typeId}
                    onDragStart={(e: DragEvent<HTMLLIElement>) => {
                      e.dataTransfer.setData(nodeTypeFormat, d.typeId);
                      e.dataTransfer.setData('text/plain', d.displayName);
                      e.dataTransfer.effectAllowed = 'copy';
                    }}
                    onKeyDown={(e: KeyboardEvent<HTMLLIElement>) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); add(d); } }}
                    onDoubleClick={() => add(d)}
                  >
                    <Text weight="semibold">{d.displayName}</Text>
                    <Caption1 className={styles.muted}>{reason ?? d.description}</Caption1>
                  </li>
                );
                return reason === null ? entry : <Tooltip key={`${g.id}-${d.typeId}`} content={reason} relationship="description">{entry}</Tooltip>;
              })}
            </ul>
          </section>
        ))}
      </div>
    </nav>
  );
}
