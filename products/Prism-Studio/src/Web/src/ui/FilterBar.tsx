// Filters above a list (design 12, section 5.1): a search field and filter chips; the active filters are in the address (the caller keeps them
// with useUrlState); "Clear filters" appears when any is set. `/` focuses the search (section 5.6).
import {
  Button, makeStyles, Menu, MenuItemCheckbox, MenuList, MenuPopover, MenuTrigger, SearchBox, Tag, TagGroup, tokens,
} from '@fluentui/react-components';
import { ChevronDownRegular } from '@fluentui/react-icons';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

const useStyles = makeStyles({
  bar: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, flexWrap: 'wrap', minHeight: '40px' },
  search: { width: '280px', maxWidth: '100%' },
});

export interface FilterOption {
  value: string;
  label: string;
}

export interface FilterDefinition {
  id: string;
  label: string;
  options: readonly FilterOption[];
  selected: readonly string[];
  onChange: (values: string[]) => void;
}

export interface FilterBarProps {
  search: string;
  onSearch: (value: string) => void;
  /** "Search solutions". */
  searchLabel: string;
  filters?: readonly FilterDefinition[];
  onClear: () => void;
}

/** A search that waits for typing to pause before it filters, so that a list of 1,000 rows answers within 200 ms of the pause. */
function useDebounced(value: string, apply: (v: string) => void, ms = 200) {
  const latest = useRef(apply);
  useEffect(() => { latest.current = apply; });
  useEffect(() => {
    const timer = setTimeout(() => latest.current(value), ms);
    return () => clearTimeout(timer);
  }, [value, ms]);
}

export function FilterBar({ search, onSearch, searchLabel, filters = [], onClear }: FilterBarProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [text, setText] = useState(search);
  const input = useRef<HTMLInputElement | null>(null);
  useDebounced(text, (v) => { if (v !== search) onSearch(v); });

  useEffect(() => {
    const focus = (e: KeyboardEvent) => {
      const target = e.target as HTMLElement | null;
      if (e.key !== '/' || e.ctrlKey || e.metaKey || e.altKey || target?.closest('input,textarea,select,[contenteditable]')) return;
      e.preventDefault();
      input.current?.focus();
    };
    window.addEventListener('keydown', focus);
    return () => window.removeEventListener('keydown', focus);
  }, []);

  const active = text !== '' || search !== '' || filters.some((f) => f.selected.length > 0);
  const chips = filters.flatMap((f) => f.selected.map((v) => ({ filter: f, value: v, label: f.options.find((o) => o.value === v)?.label ?? v })));

  return (
    <div className={styles.bar} role="search">
      <SearchBox ref={(el: HTMLInputElement | null) => { input.current = el; }} className={styles.search} value={text} aria-label={searchLabel} placeholder={searchLabel}
        onChange={(_, d) => setText(d.value)} dismiss={{ 'aria-label': t('filter.clearSearch') }} />
      {filters.map((f) => (
        <Menu key={f.id} checkedValues={{ [f.id]: [...f.selected] }} onCheckedValueChange={(_, d) => f.onChange(d.checkedItems)}>
          <MenuTrigger disableButtonEnhancement>
            <Button appearance={f.selected.length > 0 ? 'primary' : 'secondary'} icon={<ChevronDownRegular />} iconPosition="after">
              {f.selected.length > 0 ? t('filter.withCount', { label: f.label, count: f.selected.length }) : f.label}
            </Button>
          </MenuTrigger>
          <MenuPopover>
            <MenuList>
              {f.options.map((o) => <MenuItemCheckbox key={o.value} name={f.id} value={o.value}>{o.label}</MenuItemCheckbox>)}
            </MenuList>
          </MenuPopover>
        </Menu>
      ))}
      {chips.length > 0 && (
        <TagGroup aria-label={t('filter.active')} onDismiss={(_, d) => {
          const chip = chips.find((c) => `${c.filter.id}:${c.value}` === d.value);
          if (chip) chip.filter.onChange(chip.filter.selected.filter((v) => v !== chip.value));
        }}>
          {chips.map((c) => (
            <Tag key={`${c.filter.id}:${c.value}`} value={`${c.filter.id}:${c.value}`} dismissible size="small"
              aria-label={t('filter.remove', { label: c.label })} dismissIcon={{ 'aria-hidden': true }}>
              {c.label}
            </Tag>
          ))}
        </TagGroup>
      )}
      {active && <Button appearance="subtle" onClick={() => { setText(''); onClear(); }}>{t('filter.clear')}</Button>}
    </div>
  );
}
