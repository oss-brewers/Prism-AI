// The side panel (design 12, section 4.1): the detail of a selected row or a quick edit, beside the content from 1024 px and over it below.
// Resizable from 360 to 720 px, its size kept per person; Escape closes it; it links to the object's full page. A complementary landmark.
import {
  Button, DrawerBody, DrawerHeader, DrawerHeaderTitle, InlineDrawer, makeStyles, OverlayDrawer, tokens, Tooltip,
} from '@fluentui/react-components';
import { DismissRegular, OpenRegular } from '@fluentui/react-icons';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { usePreferences } from '@/lib/preferences';
import { breakpoints, useMinWidth } from './media';
import { ResizeHandle } from './ResizeHandle';

export const panelBounds = { min: 360, max: 720, initial: 440 } as const;

const useStyles = makeStyles({
  inline: { display: 'flex', height: '100%', borderLeft: `1px solid ${tokens.colorNeutralStroke2}` },
  drawer: { height: '100%' },
  actions: { display: 'flex', gap: tokens.spacingHorizontalXXS },
});

export interface SidePanelProps {
  open: boolean;
  title: string;
  onClose: () => void;
  children: ReactNode;
  /** The object's full page. */
  fullPage?: string;
  /** Where its size is kept ("runs"). */
  sizeKey?: string;
}

export function SidePanel({ open, title, onClose, children, fullPage, sizeKey = 'side-panel' }: SidePanelProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const beside = useMinWidth(breakpoints.medium);
  const stored = usePreferences((s) => s.panelSizes[sizeKey]);
  const setSize = usePreferences((s) => s.setPanelSize);
  const width = stored ?? panelBounds.initial;

  const header = (
    <DrawerHeader>
      <DrawerHeaderTitle action={
        <span className={styles.actions}>
          {fullPage !== undefined && (
            <Tooltip content={t('panel.openFullPage')} relationship="label">
              <Button as="a" appearance="subtle" icon={<OpenRegular />} href={fullPage}
                onClick={(e) => { if (!e.ctrlKey && !e.metaKey) { e.preventDefault(); void navigate(fullPage); } }} />
            </Tooltip>
          )}
          <Tooltip content={t('common.close')} relationship="label">
            <Button appearance="subtle" icon={<DismissRegular />} onClick={onClose} />
          </Tooltip>
        </span>
      }>
        {title}
      </DrawerHeaderTitle>
    </DrawerHeader>
  );

  if (!beside) {
    return (
      <OverlayDrawer open={open} position="end" size="medium" onOpenChange={(_, d) => { if (!d.open) onClose(); }} aria-label={title}>
        {header}
        <DrawerBody>{children}</DrawerBody>
      </OverlayDrawer>
    );
  }
  if (!open) return null;
  return (
    <aside className={styles.inline} aria-label={title}
      onKeyDown={(e) => { if (e.key === 'Escape' && !e.defaultPrevented) { e.stopPropagation(); onClose(); } }}>
      <ResizeHandle label={t('panel.resize')} value={width} min={panelBounds.min} max={panelBounds.max} defaultValue={panelBounds.initial}
        direction="shrink" onChange={(v) => setSize(sizeKey, v)} />
      <InlineDrawer open position="end" className={styles.drawer} style={{ width }}>
        {header}
        <DrawerBody>{children}</DrawerBody>
      </InlineDrawer>
    </aside>
  );
}
