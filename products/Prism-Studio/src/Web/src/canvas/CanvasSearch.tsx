// Search on the canvas (design 12, section 6.4; Ctrl F): the steps whose name or type matches, as a list; choosing one selects it, brings it
// into view and opens its settings.
import { useReactFlow } from '@xyflow/react';
import { SearchRegular } from '@fluentui/react-icons';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { announce } from '@/lib/announce';
import { matchScore } from '@/lib/match';
import { Button, Caption1, Input, makeStyles, Popover, PopoverSurface, PopoverTrigger, Text, tokens, Tooltip } from '@/ui/primitives';
import { useCanvas, useCanvasStore } from './store';

const useStyles = makeStyles({
  surface: { display: 'grid', gap: tokens.spacingVerticalS, width: '320px' },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: '2px', maxHeight: '320px', overflowY: 'auto' },
  option: { width: '100%', justifyContent: 'start', textAlign: 'start', display: 'grid', justifyItems: 'start' },
  muted: { color: tokens.colorNeutralForeground3 },
});

export function CanvasSearch({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const store = useCanvasStore();
  const flow = useReactFlow();
  const [query, setQuery] = useState('');
  const content = useCanvas((s) => s.contentRevision);
  const found = useMemo(() => {
    const s = store.getState();
    if (query.trim() === '') return [];
    return s.nodes
      .map((n) => ({ id: n.id, name: n.data.node.name ?? n.id, type: s.catalogue.get(n.data.node.type)?.displayName ?? n.data.node.type }))
      .map((n) => ({ ...n, score: matchScore(query, n.name, n.type, n.id) }))
      .filter((n): n is typeof n & { score: number } => n.score !== null && n.score >= 60)
      .sort((a, b) => b.score - a.score)
      .slice(0, 20);
  // content is the trigger: names change with the document's content.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [query, content, store]);
  const choose = (id: string, name: string) => {
    const s = store.getState();
    s.select([id]);
    s.focus(id);
    s.openConfig(id);
    void flow.fitView({ nodes: [{ id }], duration: 0, maxZoom: 1 });
    announce(t('canvas.search.found', { name }));
    onOpenChange(false);
    setQuery('');
  };
  return (
    <Popover open={open} onOpenChange={(_, d) => onOpenChange(d.open)} positioning="below-end" trapFocus>
      <PopoverTrigger disableButtonEnhancement>
        <Tooltip content={t('canvas.search.title')} relationship="label">
          <Button appearance="subtle" icon={<SearchRegular />} />
        </Tooltip>
      </PopoverTrigger>
      <PopoverSurface className={styles.surface} aria-label={t('canvas.search.title')}>
        <Input autoFocus value={query} aria-label={t('canvas.search.field')} placeholder={t('canvas.search.field')} onChange={(_, d) => setQuery(d.value)}
          onKeyDown={(e) => { if (e.key === 'Enter' && found[0]) { e.preventDefault(); choose(found[0].id, found[0].name); } }} />
        {query.trim() !== '' && (found.length === 0 ? <Caption1 className={styles.muted}>{t('canvas.search.none')}</Caption1> : (
          <ul className={styles.list} aria-label={t('canvas.search.results')}>
            {found.map((n) => (
              <li key={n.id}>
                <Button appearance="subtle" className={styles.option} onClick={() => choose(n.id, n.name)}>
                  <Text>{n.name}</Text>
                  <Caption1 className={styles.muted}>{n.type}</Caption1>
                </Button>
              </li>
            ))}
          </ul>
        ))}
      </PopoverSurface>
    </Popover>
  );
}
