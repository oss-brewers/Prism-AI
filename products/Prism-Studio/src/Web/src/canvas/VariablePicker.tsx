// The reference picker (L10, section 6.7; STU-CNV-5): the system's variables, the declared conversation and environment entries, and the
// outputs of each step that can reach this one, marked "always" where it runs first on every path and "sometimes" where it does not. What
// the field cannot take is shown disabled with the reason.
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button, Caption1, Input, makeStyles, Popover, PopoverSurface, PopoverTrigger, Text, tokens } from '@/ui/primitives';
import { BracesVariableRegular } from '@fluentui/react-icons';
import { matchScore } from '@/lib/match';
import { graphOf, dominators, reachOf } from './reach';
import { systemKeys } from './references';
import { useCanvas } from './store';

interface Option {
  reference: string;
  label: string;
  group: string;
  note?: string;
  disabled?: string;
}

const useStyles = makeStyles({
  surface: { width: '340px', display: 'grid', gap: tokens.spacingVerticalS, maxHeight: '420px' },
  list: { listStyleType: 'none', margin: 0, padding: 0, overflowY: 'auto', display: 'grid', gap: '2px' },
  option: { width: '100%', justifyContent: 'space-between', fontFamily: tokens.fontFamilyMonospace },
  muted: { color: tokens.colorNeutralForeground3 },
});

export function useReferenceOptions(nodeId: string, acceptsSecrets: boolean): Option[] {
  const { t } = useTranslation();
  const nodes = useCanvas((s) => s.nodes);
  const edges = useCanvas((s) => s.edges);
  const base = useCanvas((s) => s.base);
  const catalogue = useCanvas((s) => s.catalogue);
  const options: Option[] = systemKeys.map((k) => ({ reference: `{{sys.${k}}}`, label: `sys.${k}`, group: t('canvas.picker.system') }));
  for (const v of base.variables?.conversation ?? []) options.push({ reference: `{{conv.${v.key}}}`, label: `conv.${v.key}`, group: t('canvas.picker.conversation') });
  for (const v of base.variables?.environment ?? []) {
    options.push({
      reference: `{{env.${v.key}}}`, label: `env.${v.key}`, group: t('canvas.picker.environment'),
      ...(v.secret && !acceptsSecrets ? { disabled: t('canvas.picker.secret') } : {}),
    });
  }
  const begin = nodes.find((n) => n.data.node.type === 'begin');
  const graph = graphOf({ nodes: nodes.map((n) => n.data.node), edges: edges.map((e) => ({ from: e.source, to: e.target })) });
  const idom = begin ? dominators(graph, begin.id) : new Map<string, string>();
  for (const n of nodes) {
    if (n.id === nodeId) continue;
    const reach = reachOf(graph, idom, n.id, nodeId);
    for (const value of catalogue.get(n.data.node.type)?.outputValues ?? []) {
      options.push({
        reference: `{{${n.id}.${value.name}}}`, label: `${n.data.node.name ?? n.id} · ${value.name}`, group: t('canvas.picker.steps'),
        ...(reach === 'never' ? { disabled: t('canvas.picker.never') } : { note: reach === 'always' ? t('canvas.picker.always') : t('canvas.picker.sometimes') }),
      });
    }
  }
  return options;
}

export function VariablePicker({ nodeId, acceptsSecrets = false, onPick, label }: { nodeId: string; acceptsSecrets?: boolean; onPick: (reference: string) => void; label: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState('');
  const options = useReferenceOptions(nodeId, acceptsSecrets).filter((o) => matchScore(query, o.label, o.group) !== null);
  return (
    <Popover open={open} onOpenChange={(_, d) => setOpen(d.open)} trapFocus positioning="below-end">
      <PopoverTrigger disableButtonEnhancement>
        <Button size="small" appearance="subtle" icon={<BracesVariableRegular />} aria-label={label}>{t('canvas.picker.insert')}</Button>
      </PopoverTrigger>
      <PopoverSurface className={styles.surface} aria-label={t('canvas.picker.title')}>
        <Input autoFocus value={query} onChange={(_, d) => setQuery(d.value)} aria-label={t('canvas.picker.search')} placeholder={t('canvas.picker.search')} />
        <ul className={styles.list} aria-label={t('canvas.picker.title')}>
          {options.map((o) => (
            <li key={o.reference}>
              <Button className={styles.option} appearance="subtle" size="small" disabled={o.disabled !== undefined}
                onClick={() => { onPick(o.reference); setOpen(false); setQuery(''); }}>
                <span>{o.label}</span>
                <Caption1 className={styles.muted}>{o.disabled ?? o.note ?? o.group}</Caption1>
              </Button>
            </li>
          ))}
          {options.length === 0 && <li><Text className={styles.muted}>{t('canvas.picker.nothing')}</Text></li>}
        </ul>
      </PopoverSurface>
    </Popover>
  );
}
