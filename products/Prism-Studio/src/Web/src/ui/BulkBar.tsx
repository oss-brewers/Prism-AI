// The bulk bar (design 12, section 5.1) replaces the filter bar while rows are selected: how many, what can be done to all of them, and a way
// back to none.
import { Button, makeStyles, Text, Toolbar, tokens } from '@fluentui/react-components';
import { DismissRegular } from '@fluentui/react-icons';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';

const useStyles = makeStyles({
  bar: {
    display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalM, minHeight: '40px', paddingInline: tokens.spacingHorizontalS,
    backgroundColor: tokens.colorBrandBackground2, borderRadius: tokens.borderRadiusMedium,
  },
});

export function BulkBar({ count, onClear, children }: { count: number; onClear: () => void; children: ReactNode }) {
  const { t } = useTranslation();
  const styles = useStyles();
  return (
    <Toolbar className={styles.bar} aria-label={t('bulk.toolbar')}>
      <Text weight="semibold" aria-live="polite">{t('bulk.selected', { count })}</Text>
      {children}
      <Button appearance="subtle" icon={<DismissRegular />} onClick={onClear}>{t('bulk.clear')}</Button>
    </Toolbar>
  );
}
