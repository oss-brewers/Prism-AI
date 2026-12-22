import {
  Badge,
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
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { messageOf } from '@/api/hooks';
import { currentFormat } from '@/i18n/format';

import { useCanvas, useCanvasStoreApi } from './canvasStore';
import { diffCanvases, type CanvasDiff, type DraftSource } from './draftSource';

const useStyles = makeStyles({
  panel: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  list: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    margin: 0,
    padding: 0,
    listStyle: 'none',
  },
  version: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
    padding: tokens.spacingHorizontalS,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  hint: { color: tokens.colorNeutralForeground3 },
});

function DiffSummary({ diff }: { readonly diff: CanvasDiff }) {
  const { t } = useTranslation('canvas');
  const none = diff.added.length + diff.removed.length + diff.changed.length + diff.edges === 0;
  return (
    <Text role="status">
      {none
        ? t('versions.same')
        : t('versions.diff', {
            added: String(diff.added.length),
            removed: String(diff.removed.length),
            changed: String(diff.changed.length),
            edges: String(diff.edges),
          })}
    </Text>
  );
}

interface VersionsPanelProps {
  readonly source: DraftSource;
  /** The key of the versions in the query cache, which a publish refreshes. */
  readonly queryKey: readonly unknown[];
  /** Saves the draft before it is published, so that what is published is what the person sees. */
  readonly beforePublish?: () => Promise<void>;
  /** Makes a version the draft. */
  readonly onRestore: (number: number) => Promise<void>;
}

/**
 * The versions of a canvas (FR-AGT-004): publish the draft with notes, with a summary of what differs from the latest
 * version; list the versions; view one beside the draft; restore one as the draft, after a confirmation. Publishing is
 * refused while the checklist has errors.
 */
export function VersionsPanel({ source, queryKey, beforePublish, onRestore }: VersionsPanelProps) {
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const store = useCanvasStoreApi();
  const queryClient = useQueryClient();
  const hasErrors = useCanvas((state) => state.issues.some((issue) => issue.severity === 'error'));
  const revision = useCanvas((state) => state.revision);
  const versions = useQuery({ queryKey, queryFn: source.versions });
  const latest = versions.data?.reduce<number | undefined>((top, item) => Math.max(top ?? 0, item.number), undefined);
  const latestCanvas = useQuery({
    queryKey: [...queryKey, latest],
    queryFn: () => source.version(latest ?? 0),
    enabled: latest !== undefined,
  });
  const [notes, setNotes] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | undefined>();
  const [viewing, setViewing] = useState<{ number: number; diff: CanvasDiff } | undefined>();
  const [restoring, setRestoring] = useState<number | undefined>();
  const pendingDiff =
    latestCanvas.data && revision >= 0 ? diffCanvases(latestCanvas.data, store.getState().document()) : undefined;

  const publish = async () => {
    setBusy(true);
    setError(undefined);
    try {
      await beforePublish?.();
      await source.publish(notes.trim().length > 0 ? notes.trim() : undefined);
      setNotes('');
      await queryClient.invalidateQueries({ queryKey });
    } catch (failure) {
      setError(messageOf(failure));
    } finally {
      setBusy(false);
    }
  };

  const view = async (number: number) => {
    const canvas = await source.version(number);
    setViewing({ number, diff: diffCanvases(canvas, store.getState().document()) });
  };

  return (
    <section className={styles.panel} aria-label={t('versions.title')}>
      <Field label={t('versions.notes')}>
        <Textarea
          value={notes}
          onChange={(_, data) => {
            setNotes(data.value);
          }}
        />
      </Field>
      {pendingDiff ? <DiffSummary diff={pendingDiff} /> : null}
      {hasErrors ? <Text className={styles.hint}>{t('versions.blocked')}</Text> : null}
      <div className={styles.row}>
        <Button appearance="primary" disabled={hasErrors || busy} onClick={() => void publish()}>
          {t('versions.publish')}
        </Button>
      </div>
      {error ? <Text role="alert">{error}</Text> : null}
      <ul className={styles.list}>
        {(versions.data ?? []).map((version) => (
          <li key={version.number} className={styles.version}>
            <div className={styles.row}>
              <Text weight="semibold">{t('versions.number', { number: String(version.number) })}</Text>
              {version.name ? <Text>{version.name}</Text> : null}
              {version.isPublished ? <Badge>{t('versions.inUse')}</Badge> : null}
              <Text className={styles.hint}>{currentFormat().dateTime(version.publishedAt)}</Text>
            </div>
            {version.notes ? <Text>{version.notes}</Text> : null}
            {viewing?.number === version.number ? <DiffSummary diff={viewing.diff} /> : null}
            <div className={styles.row}>
              <Button onClick={() => void view(version.number)}>{t('versions.view')}</Button>
              <Button
                onClick={() => {
                  setRestoring(version.number);
                }}
              >
                {t('versions.restore')}
              </Button>
            </div>
          </li>
        ))}
      </ul>
      <Dialog
        open={restoring !== undefined}
        onOpenChange={(_, data) => {
          if (!data.open) {
            setRestoring(undefined);
          }
        }}
      >
        <DialogSurface>
          <DialogBody>
            <DialogTitle>{t('versions.restoreTitle', { number: String(restoring ?? '') })}</DialogTitle>
            <DialogContent>{t('versions.restoreText')}</DialogContent>
            <DialogActions>
              <Button
                appearance="primary"
                onClick={() => {
                  const number = restoring ?? 0;
                  setRestoring(undefined);
                  void onRestore(number).catch((failure: unknown) => {
                    setError(messageOf(failure));
                  });
                }}
              >
                {t('versions.restoreConfirm')}
              </Button>
              <Button
                onClick={() => {
                  setRestoring(undefined);
                }}
              >
                {t('versions.cancel')}
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
    </section>
  );
}
