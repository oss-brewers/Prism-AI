// What a kind adds above its canvas (design 12, section 6.4): a team's pattern, chosen first because it decides what a connection means,
// and changeable later; and the design's budget as one bar: a run's estimated cost against the ceiling of its limits, and for a team its
// agents and depth against theirs (STU-CNV-8).
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { announce } from '@/lib/announce';
import { formatCurrency } from '@/lib/format';
import { Button, Caption1, Card, Field, makeStyles, ProgressBar, Radio, RadioGroup, Select, Text, tokens } from '@/ui/primitives';
import { budgetOf } from './estimates';
import { teamPatterns } from './layout/kinds';
import { useCanvas, useCanvasStore } from './store';

const useStyles = makeStyles({
  bar: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalL, flexWrap: 'wrap', padding: `${tokens.spacingVerticalXXS} ${tokens.spacingHorizontalM}` },
  meter: { display: 'grid', gap: '2px', minWidth: '160px' },
  chooser: { position: 'absolute', inset: 0, display: 'grid', placeItems: 'center', zIndex: 6, pointerEvents: 'none' },
  card: { pointerEvents: 'auto', maxWidth: '560px', display: 'grid', gap: tokens.spacingVerticalM, padding: tokens.spacingHorizontalXL },
});

type Pattern = (typeof teamPatterns)[number];

function useSettings() {
  const settings = useCanvas((s) => s.base.settings);
  const store = useCanvasStore();
  const setPattern = (pattern: Pattern) => store.getState().updateSettings({ ...(store.getState().base.settings ?? {}), pattern });
  return { settings, setPattern };
}

/** A team without a pattern: the choice comes before anything is placed. */
export function PatternChooser() {
  const { t } = useTranslation();
  const styles = useStyles();
  const { setPattern } = useSettings();
  const [choice, setChoice] = useState<Pattern>('supervisor');
  return (
    <div className={styles.chooser}>
      <Card className={styles.card} role="group" aria-label={t('team.chooseTitle')}>
        <Text weight="semibold" size={400}>{t('team.chooseTitle')}</Text>
        <Text>{t('team.chooseIntro')}</Text>
        <RadioGroup value={choice} onChange={(_, d) => setChoice(d.value as Pattern)}>
          {teamPatterns.map((p) => <Radio key={p} value={p} label={{ children: <><Text weight="semibold">{t(`team.pattern.${p}`)}</Text><Caption1 block>{t(`team.patternHint.${p}`)}</Caption1></> }} />)}
        </RadioGroup>
        <span><Button appearance="primary" onClick={() => { setPattern(choice); announce(t('team.chosen', { pattern: t(`team.pattern.${choice}`) })); }}>{t('team.use')}</Button></span>
      </Card>
    </div>
  );
}

export function KindBar() {
  const { t } = useTranslation();
  const styles = useStyles();
  const kind = useCanvas((s) => s.base.kind);
  // The budget reads the document's content, which a move does not change: it follows the content's revision, not every drag step.
  const content = useCanvas((s) => s.contentRevision);
  const store = useCanvasStore();
  const estimates = useCanvas((s) => s.estimates);
  const readOnly = useCanvas((s) => s.readOnly);
  const { settings, setPattern } = useSettings();
  const budget = useMemo(() => {
    const s = store.getState();
    return budgetOf(kind, s.nodes.map((n) => n.data.node), s.edges.map((e) => e.data!.edge), settings, estimates);
  // content is the trigger: the nodes and edges are read from the store when it changes.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [kind, content, settings, estimates, store]);
  const pattern = typeof settings?.pattern === 'string' ? settings.pattern : undefined;
  if (kind !== 'team' && !budget.cost) return null;

  const meter = (label: string, used: number, ceiling: number | undefined, text: string) => (
    <div className={styles.meter}>
      <Caption1>{label}: {text}</Caption1>
      {ceiling !== undefined && <ProgressBar value={Math.min(1, used / ceiling)} max={1} thickness="large" color={used > ceiling ? 'error' : used > 0.8 * ceiling ? 'warning' : 'brand'} aria-label={label} />}
    </div>
  );

  return (
    <div className={styles.bar} role="group" aria-label={t('budget.title')}>
      {kind === 'team' && pattern && (
        <Field label={t('team.patternLabel')} orientation="horizontal">
          <Select value={pattern} disabled={readOnly !== false} onChange={(_, d) => setPattern(d.value as Pattern)}>
            {teamPatterns.map((p) => <option key={p} value={p}>{t(`team.pattern.${p}`)}</option>)}
          </Select>
        </Field>
      )}
      {budget.cost && meter(t('budget.cost'), budget.cost.estimate, budget.cost.ceiling,
        budget.cost.ceiling !== undefined
          ? t('budget.ofCeiling', { used: formatCurrency(budget.cost.estimate, budget.cost.currency), ceiling: formatCurrency(budget.cost.ceiling, budget.cost.currency) })
          : formatCurrency(budget.cost.estimate, budget.cost.currency))}
      {budget.agents && meter(t('budget.agents'), budget.agents.used, budget.agents.ceiling, t('budget.ofCeiling', { used: String(budget.agents.used), ceiling: String(budget.agents.ceiling) }))}
      {budget.depth && meter(t('budget.depth'), budget.depth.used, budget.depth.ceiling, t('budget.ofCeiling', { used: String(budget.depth.used), ceiling: String(budget.depth.ceiling) }))}
    </div>
  );
}
