import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Text,
  Textarea,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { debugNode, type DebugNodeResponse } from '@/api/agentRuns';
import { messageOf } from '@/api/hooks';
import { validation } from '@/components/validation';

import { TracePanel } from './TracePanel';

const useStyles = makeStyles({
  content: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  code: { fontFamily: tokens.fontFamilyMonospace, whiteSpace: 'pre-wrap', fontSize: tokens.fontSizeBase200, margin: 0 },
});

interface DebugNodeDialogProps {
  readonly agentId: string;
  /** The node to run alone; the dialog is open while one is given. */
  readonly nodeId: string | null;
  readonly onClose: () => void;
  /** Runs the node; a test gives a scripted one. */
  readonly runner?: typeof debugNode;
}

function parse(text: string): { value?: unknown; error?: boolean } {
  if (text.trim().length === 0) {
    return {};
  }

  try {
    return { value: JSON.parse(text) as unknown };
  } catch {
    return { error: true };
  }
}

/**
 * Runs one node alone (FR-AGT-042): the person gives the outputs of the nodes it reads and the system values it reads,
 * as JSON, and sees its outputs and its events.
 */
export function DebugNodeDialog({ agentId, nodeId, onClose, runner = debugNode }: DebugNodeDialogProps) {
  const styles = useStyles();
  const { t } = useTranslation('agents');
  const [nodes, setNodes] = useState('');
  const [query, setQuery] = useState('');
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState<DebugNodeResponse | undefined>();
  const [error, setError] = useState<string | undefined>();
  const parsed = parse(nodes);

  const run = async () => {
    if (!nodeId || parsed.error) {
      return;
    }

    setBusy(true);
    setError(undefined);
    try {
      setResult(
        await runner(agentId, nodeId, {
          ...(parsed.value === undefined ? {} : { nodes: parsed.value }),
          ...(query.trim().length > 0 ? { sys: { query: query.trim() } } : {}),
        }),
      );
    } catch (failure) {
      setError(messageOf(failure));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog
      open={nodeId !== null}
      onOpenChange={(_, data) => {
        if (!data.open) {
          setResult(undefined);
          onClose();
        }
      }}
    >
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{t('debug.title', { node: nodeId ?? '' })}</DialogTitle>
          <DialogContent className={styles.content}>
            <Field
              label={t('debug.nodes')}
              hint={t('debug.nodesHint')}
              {...validation(parsed.error ? t('debug.invalid') : undefined)}
            >
              <Textarea
                value={nodes}
                rows={5}
                onChange={(_, data) => {
                  setNodes(data.value);
                }}
              />
            </Field>
            <Field label={t('debug.query')}>
              <Textarea
                value={query}
                onChange={(_, data) => {
                  setQuery(data.value);
                }}
              />
            </Field>
            {error ? <Text role="alert">{error}</Text> : null}
            {result ? (
              <section aria-label={t('debug.result')}>
                <Text weight="semibold">{t('debug.status', { status: result.status })}</Text>
                <pre className={styles.code}>{JSON.stringify(result.outputs ?? null, null, 2)}</pre>
                <TracePanel events={result.events} />
              </section>
            ) : null}
          </DialogContent>
          <DialogActions>
            <Button appearance="primary" disabled={busy || parsed.error === true} onClick={() => void run()}>
              {t('debug.run')}
            </Button>
            <Button onClick={onClose}>{t('debug.close')}</Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
