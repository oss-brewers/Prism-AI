// `?` lists the shortcuts that work on the current screen (design 12, section 5.6): exactly the registry's, so that what is listed works.
import {
  Button, Dialog, DialogActions, DialogBody, DialogContent, DialogSurface, DialogTitle, makeStyles, Table, TableBody, TableCell,
  TableHeader, TableHeaderCell, TableRow, tokens,
} from '@fluentui/react-components';
import { useTranslation } from 'react-i18next';
import { formatShortcut } from './shortcuts';

export interface ShortcutEntry {
  id: string;
  title: string;
  shortcut: string;
}

const useStyles = makeStyles({
  keys: { fontFamily: tokens.fontFamilyMonospace, whiteSpace: 'nowrap' },
});

export function ShortcutsDialog({ open, onClose, shortcuts }: { open: boolean; onClose: () => void; shortcuts: readonly ShortcutEntry[] }) {
  const { t } = useTranslation();
  const styles = useStyles();
  return (
    <Dialog open={open} onOpenChange={(_, d) => { if (!d.open) onClose(); }}>
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{t('shortcuts.title')}</DialogTitle>
          <DialogContent>
            <Table size="small" aria-label={t('shortcuts.title')}>
              <TableHeader>
                <TableRow>
                  <TableHeaderCell>{t('shortcuts.action')}</TableHeaderCell>
                  <TableHeaderCell>{t('shortcuts.keys')}</TableHeaderCell>
                </TableRow>
              </TableHeader>
              <TableBody>
                {shortcuts.map((s) => (
                  <TableRow key={s.id}>
                    <TableCell>{s.title}</TableCell>
                    <TableCell className={styles.keys}>{formatShortcut(s.shortcut)}</TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </DialogContent>
          <DialogActions>
            <Button appearance="primary" onClick={onClose}>{t('common.close')}</Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
