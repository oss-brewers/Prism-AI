// A list beside its detail (L10, section 4): the list's width is kept per person; below 1024 px the detail replaces the list.
import { makeStyles, tokens } from '@fluentui/react-components';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { usePreferences } from '@/lib/preferences';
import { breakpoints, useMinWidth } from './media';
import { ResizeHandle } from './ResizeHandle';

const useStyles = makeStyles({
  root: { display: 'flex', height: '100%', minHeight: 0 },
  list: { flexShrink: 0, overflowY: 'auto', minWidth: 0 },
  detail: { flexGrow: 1, overflowY: 'auto', minWidth: 0, paddingInlineStart: tokens.spacingHorizontalL },
  single: { height: '100%', overflowY: 'auto' },
});

export interface SplitViewProps {
  list: ReactNode;
  /** The detail, or null when nothing is selected. */
  detail: ReactNode | null;
  sizeKey: string;
  min?: number;
  max?: number;
  initial?: number;
}

export function SplitView({ list, detail, sizeKey, min = 240, max = 640, initial = 320 }: SplitViewProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const wide = useMinWidth(breakpoints.medium);
  const stored = usePreferences((s) => s.panelSizes[sizeKey]);
  const setSize = usePreferences((s) => s.setPanelSize);
  const width = stored ?? initial;
  if (!wide) return <div className={styles.single}>{detail ?? list}</div>;
  return (
    <div className={styles.root}>
      <div className={styles.list} style={{ width }}>{list}</div>
      <ResizeHandle label={t('panel.resizeList')} value={width} min={min} max={max} defaultValue={initial} direction="grow"
        onChange={(v) => setSize(sizeKey, v)} />
      <div className={styles.detail}>{detail}</div>
    </div>
  );
}
