// A day's cost as one bar (design 12, section 6.11): one series in the brand's hue, thin bars rounded at the data end, a recessive grid, and a
// tooltip per column whose hit area is the whole column. A day whose cost could not be priced is not drawn as zero: it is a dashed outline
// marked "?", and its unpriced calls are named in its tooltip. The table beneath carries the same figures for anyone who does not read the
// chart.
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { UsagePoint } from '@/api/pending';
import { formatDate, formatNumber } from '@/lib/format';
import { makeStyles, tokens } from '@/ui/primitives';

const useStyles = makeStyles({
  root: { position: 'relative' },
  tip: {
    position: 'absolute', pointerEvents: 'none', padding: `${tokens.spacingVerticalXXS} ${tokens.spacingHorizontalS}`, borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground1, boxShadow: tokens.shadow8, color: tokens.colorNeutralForeground1, fontSize: tokens.fontSizeBase200, whiteSpace: 'nowrap',
  },
});

const width = 640;
const height = 180;
const pad = { top: 12, right: 8, bottom: 24, left: 48 };

export function money(cost: number, currency: string): string {
  return formatNumber(cost, { style: 'currency', currency, minimumFractionDigits: 2, maximumFractionDigits: cost !== 0 && Math.abs(cost) < 1 ? 4 : 2 });
}

export function UsageChart({ points, label }: { points: readonly UsagePoint[]; label: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [hover, setHover] = useState<number | null>(null);
  const costs = points.map((p) => (p.cost === null || p.cost === undefined ? null : Number(p.cost)));
  const max = Math.max(0, ...costs.filter((c): c is number => c !== null)) || 1;
  const plotW = width - pad.left - pad.right;
  const plotH = height - pad.top - pad.bottom;
  const column = points.length > 0 ? plotW / points.length : plotW;
  const bar = Math.max(4, Math.min(24, column - 2));
  const y = (v: number) => pad.top + plotH - (v / max) * plotH;
  const ticks = [0, max / 2, max];
  const currency = points[0]?.currency ?? 'GBP';
  const tipOf = (i: number) => {
    const p = points[i]!;
    const c = costs[i] ?? null;
    return `${formatDate(p.day)}: ${c === null ? t('operate.usage.unpricedDay', { calls: formatNumber(p.unpricedCalls) }) : money(c, currency)}${c !== null && p.unpricedCalls > 0 ? ` · ${t('operate.usage.plusUnpriced', { calls: formatNumber(p.unpricedCalls) })}` : ''}`;
  };
  return (
    <div className={styles.root}>
      <svg viewBox={`0 0 ${width} ${height}`} width="100%" role="img" aria-label={label} onMouseLeave={() => setHover(null)}>
        {ticks.map((v) => (
          <g key={v}>
            <line x1={pad.left} x2={width - pad.right} y1={y(v)} y2={y(v)} stroke={tokens.colorNeutralStroke2} strokeWidth={1} />
            <text x={pad.left - 6} y={y(v) + 4} textAnchor="end" fontSize={11} fill={tokens.colorNeutralForeground3}>{money(v, currency)}</text>
          </g>
        ))}
        {points.map((p, i) => {
          const x = pad.left + i * column + (column - bar) / 2;
          const c = costs[i] ?? null;
          const top = c === null ? pad.top + plotH - 16 : y(c);
          const h = Math.max(c === null ? 16 : 1, pad.top + plotH - top);
          return (
            <g key={p.day} onMouseEnter={() => setHover(i)} onFocus={() => setHover(i)} onBlur={() => setHover(null)} tabIndex={0} aria-label={tipOf(i)} role="graphics-symbol">
              <rect x={pad.left + i * column} y={pad.top} width={column} height={plotH} fill="transparent" />
              {c === null ? (
                <>
                  <rect x={x} y={top} width={bar} height={h} rx={4} fill="none" stroke={tokens.colorNeutralForeground3} strokeDasharray="3 2" strokeWidth={1.5} data-unpriced="true" />
                  <text x={x + bar / 2} y={top - 4} textAnchor="middle" fontSize={11} fill={tokens.colorNeutralForeground2}>?</text>
                </>
              ) : (
                <path d={`M${x},${top + h} V${top + Math.min(4, h)} Q${x},${top} ${x + Math.min(4, bar / 2)},${top} H${x + bar - Math.min(4, bar / 2)} Q${x + bar},${top} ${x + bar},${top + Math.min(4, h)} V${top + h} Z`}
                  fill={hover === i ? tokens.colorBrandBackgroundHover : tokens.colorBrandBackground} />
              )}
              {(points.length <= 10 || i % Math.ceil(points.length / 7) === 0) && (
                <text x={pad.left + i * column + column / 2} y={height - 6} textAnchor="middle" fontSize={11} fill={tokens.colorNeutralForeground3}>{formatDate(p.day).replace(/\s?\d{4}$/, '')}</text>
              )}
            </g>
          );
        })}
      </svg>
      {hover !== null && points[hover] && (
        <div className={styles.tip} role="tooltip" style={{ left: `${((pad.left + hover * column + column / 2) / width) * 100}%`, top: 0, transform: 'translateX(-50%)' }}>{tipOf(hover)}</div>
      )}
    </div>
  );
}
