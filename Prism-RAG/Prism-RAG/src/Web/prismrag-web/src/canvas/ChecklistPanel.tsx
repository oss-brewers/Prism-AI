import { Badge, Button, Text, makeStyles, tokens } from '@fluentui/react-components';
import { useTranslation } from 'react-i18next';

import { useCanvas, useCanvasStoreApi } from './canvasStore';

const useStyles = makeStyles({
  panel: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalS },
  list: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
    margin: 0,
    padding: 0,
    listStyle: 'none',
  },
  item: {
    justifyContent: 'flex-start',
    textAlign: 'start',
    height: 'auto',
    width: '100%',
    gap: tokens.spacingHorizontalS,
  },
  header: { display: 'flex', justifyContent: 'space-between', alignItems: 'center' },
});

interface ChecklistPanelProps {
  /** Asks the server to check the draft again. */
  readonly onValidate?: () => void;
  /** Brings a node into view once it is focused. */
  readonly onFocusNode?: (id: string) => void;
}

/**
 * The server's checklist of the draft (design 04, section 4): each error and warning with the node it is about. Choosing
 * one focuses its node. Saving is always allowed; publishing needs a list without errors.
 */
export function ChecklistPanel({ onValidate, onFocusNode }: ChecklistPanelProps) {
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const store = useCanvasStoreApi();
  const issues = useCanvas((state) => state.issues);
  const names = useCanvas((state) => state.nodes);
  const nameOf = (id: string) => {
    const node = names.find((candidate) => candidate.id === id);
    return node?.data.name ?? id;
  };

  return (
    <section className={styles.panel} aria-label={t('checklist.title')}>
      <div className={styles.header}>
        <Text weight="semibold">{t('checklist.title')}</Text>
        {onValidate ? <Button onClick={onValidate}>{t('checklist.check')}</Button> : null}
      </div>
      {issues.length === 0 ? <Text>{t('checklist.clean')}</Text> : null}
      <ul className={styles.list}>
        {issues.map((issue, index) => (
          <li key={`${issue.code}-${issue.nodeId ?? ''}-${String(index)}`}>
            <Button
              className={styles.item}
              appearance="subtle"
              disabled={issue.nodeId === null}
              onClick={() => {
                if (issue.nodeId !== null) {
                  store.getState().focus(issue.nodeId);
                  onFocusNode?.(issue.nodeId);
                }
              }}
            >
              <Badge color={issue.severity === 'error' ? 'danger' : 'warning'}>
                {issue.severity === 'error' ? t('checklist.error') : t('checklist.warning')}
              </Badge>
              <span>
                {issue.nodeId === null ? '' : `${nameOf(issue.nodeId)}: `}
                {issue.message}
              </span>
            </Button>
          </li>
        ))}
      </ul>
    </section>
  );
}
