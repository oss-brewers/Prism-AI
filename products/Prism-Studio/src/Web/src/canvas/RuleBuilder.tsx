// The rule builder (L10, section 6.6; L03, section 2.5; STU-CNV-9): rows of left, operator and right, grouped by "all" or "any". A rule is a
// structure; the canvas never stores a condition as text.
import { useTranslation } from 'react-i18next';
import { Button, Input, makeStyles, Select, tokens } from '@/ui/primitives';
import { AddRegular, DeleteRegular } from '@fluentui/react-icons';
import { VariablePicker } from './VariablePicker';

export interface Leaf {
  left: string;
  operator: string;
  right?: unknown;
}

export type Rule = { all: (Leaf | Rule)[] } | { any: (Leaf | Rule)[] };

export const operators = ['equals', 'not_equals', 'gt', 'gte', 'lt', 'lte', 'contains', 'not_contains', 'starts_with', 'ends_with', 'matches', 'in', 'not_in', 'is_empty', 'is_not_empty'] as const;
const unary = new Set(['is_empty', 'is_not_empty']);

const useStyles = makeStyles({
  root: { display: 'grid', gap: tokens.spacingVerticalXS },
  row: { display: 'grid', gridTemplateColumns: '1fr auto 9rem 1fr auto', gap: tokens.spacingHorizontalXS, alignItems: 'center' },
  head: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center' },
});

function isLeaf(x: Leaf | Rule): x is Leaf {
  return 'operator' in x;
}

export function RuleBuilder({ nodeId, value, onChange }: { nodeId: string; value: Rule; onChange: (rule: Rule) => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const mode: 'all' | 'any' = 'any' in value ? 'any' : 'all';
  const items = ('any' in value ? value.any : value.all) ?? [];
  const leaves = items.filter(isLeaf);
  const nested = items.filter((x) => !isLeaf(x));
  const write = (next: Leaf[], m = mode) => onChange((m === 'all' ? { all: [...next, ...nested] } : { any: [...next, ...nested] }) as Rule);
  const set = (i: number, leaf: Leaf) => write(leaves.map((l, j) => (j === i ? leaf : l)));
  return (
    <div className={styles.root}>
      <div className={styles.head}>
        <Select aria-label={t('canvas.rule.mode')} value={mode} onChange={(_, d) => write(leaves, d.value as 'all' | 'any')}>
          <option value="all">{t('canvas.rule.all')}</option>
          <option value="any">{t('canvas.rule.any')}</option>
        </Select>
      </div>
      {leaves.map((leaf, i) => (
        <div key={i} className={styles.row}>
          <Input aria-label={t('canvas.rule.left', { n: i + 1 })} value={leaf.left} onChange={(_, d) => set(i, { ...leaf, left: d.value })} />
          <VariablePicker nodeId={nodeId} label={t('canvas.rule.pick', { n: i + 1 })} onPick={(r) => set(i, { ...leaf, left: r })} />
          <Select aria-label={t('canvas.rule.operator', { n: i + 1 })} value={leaf.operator} onChange={(_, d) => set(i, { ...leaf, operator: d.value })}>
            {operators.map((o) => <option key={o} value={o}>{t(`canvas.rule.op.${o}`)}</option>)}
          </Select>
          {unary.has(leaf.operator) ? <span /> : (
            <Input aria-label={t('canvas.rule.right', { n: i + 1 })} value={leaf.right === undefined ? '' : String(leaf.right)} onChange={(_, d) => set(i, { ...leaf, right: d.value })} />
          )}
          <Button appearance="subtle" icon={<DeleteRegular />} aria-label={t('canvas.rule.remove', { n: i + 1 })} onClick={() => write(leaves.filter((_, j) => j !== i))} />
        </div>
      ))}
      <Button appearance="subtle" icon={<AddRegular />} onClick={() => write([...leaves, { left: '', operator: 'equals', right: '' }])}>{t('canvas.rule.add')}</Button>
    </div>
  );
}
