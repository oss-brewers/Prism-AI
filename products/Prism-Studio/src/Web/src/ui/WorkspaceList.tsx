// The workspace switcher's panel (design 12, section 4.1): a search over the person's workspaces and the list, each with its state. Loaded
// when the switcher first opens, so that the shell's chunk does not carry the search field.
import { Button, Input, makeStyles, Text, tokens } from '@fluentui/react-components';
import { CheckmarkRegular, SearchRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { matchScore } from '@/lib/match';
import type { WorkspaceOption } from './AppShell';
import { StatusBadge } from './StatusBadge';

const useStyles = makeStyles({
  list: { listStyleType: 'none', margin: 0, padding: 0, maxHeight: '320px', overflowY: 'auto', display: 'grid', gap: tokens.spacingVerticalXXS },
  item: { width: '100%', justifyContent: 'flex-start', gap: tokens.spacingHorizontalS },
  text: { overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' },
  spacer: { width: '20px' },
});

export default function WorkspaceList({ workspaces, current, onChoose }: { workspaces: readonly WorkspaceOption[]; current: WorkspaceOption | undefined; onChoose: (slug: string) => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [query, setQuery] = useState('');
  const shown = workspaces.filter((w) => matchScore(query, w.name, w.slug) !== null);
  return (
    <>
      <Input autoFocus value={query} onChange={(_, d) => setQuery(d.value)} contentBefore={<SearchRegular aria-hidden />}
        aria-label={t('shell.workspace.search')} placeholder={t('shell.workspace.search')} />
      <ul className={styles.list} aria-label={t('shell.workspace.title')}>
        {shown.map((w) => (
          <li key={w.slug}>
            <Button className={styles.item} appearance="subtle" aria-current={w.slug === current?.slug ? 'true' : undefined}
              icon={w.slug === current?.slug ? <CheckmarkRegular /> : <span className={styles.spacer} />}
              onClick={() => onChoose(w.slug)}>
              <span className={styles.text}>{w.name}</span>
              {w.state !== undefined && <StatusBadge status={w.state} />}
            </Button>
          </li>
        ))}
        {shown.length === 0 && <li><Text>{t('shell.workspace.none')}</Text></li>}
      </ul>
    </>
  );
}
