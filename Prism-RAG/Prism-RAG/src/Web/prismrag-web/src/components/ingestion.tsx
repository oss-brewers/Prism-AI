import { Badge, Button, ProgressBar, Text, makeStyles, tokens } from '@fluentui/react-components';
import { useRef, useState, type DragEvent } from 'react';
import { useTranslation } from 'react-i18next';

import { useDatasetEvents, type IngestionRun, type UploadProgress } from '@/api/datasets';

const useStyles = makeStyles({
  zone: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'flex-start',
    rowGap: tokens.spacingVerticalS,
    padding: tokens.spacingHorizontalL,
    border: `${tokens.strokeWidthThick} dashed ${tokens.colorNeutralStroke1}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  over: { backgroundColor: tokens.colorNeutralBackground2 },
  files: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXS,
    margin: 0,
    padding: 0,
    listStyle: 'none',
  },
  error: { color: tokens.colorPaletteRedForeground1 },
  cell: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalXXS, minWidth: '140px' },
});

/** Where files are dropped or chosen for upload, several at once (FR-ING-001), with each file's progress and error. */
export function UploadDropZone({
  onFiles,
  progress,
  busy = false,
}: {
  readonly onFiles: (files: File[]) => void;
  readonly progress: readonly UploadProgress[];
  readonly busy?: boolean;
}) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const input = useRef<HTMLInputElement>(null);
  const [over, setOver] = useState(false);
  const drop = (event: DragEvent<HTMLDivElement>) => {
    event.preventDefault();
    setOver(false);
    if (event.dataTransfer.files.length > 0) {
      onFiles([...event.dataTransfer.files]);
    }
  };

  return (
    <div
      className={over ? `${styles.zone} ${styles.over}` : styles.zone}
      role="region"
      aria-label={t('upload.zone')}
      onDragOver={(event) => {
        event.preventDefault();
        setOver(true);
      }}
      onDragLeave={() => {
        setOver(false);
      }}
      onDrop={drop}
    >
      <Text>{t('upload.hint')}</Text>
      <input
        ref={input}
        type="file"
        multiple
        hidden
        aria-label={t('upload.choose')}
        onChange={(event) => {
          if (event.target.files && event.target.files.length > 0) {
            onFiles([...event.target.files]);
            event.target.value = '';
          }
        }}
      />
      <Button disabled={busy} onClick={() => input.current?.click()}>
        {t('upload.choose')}
      </Button>
      {progress.length > 0 ? (
        <ul className={styles.files} aria-label={t('upload.files')}>
          {progress.map((file) => (
            <li key={file.name}>
              <Text>{file.name}</Text>
              <ProgressBar
                aria-label={t('upload.progressOf', { name: file.name })}
                value={file.total === 0 ? 1 : file.loaded / file.total}
                {...(file.error ? { color: 'error' as const } : file.done ? { color: 'success' as const } : {})}
              />
              {file.error ? <Text className={styles.error}>{file.error}</Text> : null}
            </li>
          ))}
        </ul>
      ) : null}
    </div>
  );
}

const statusColours: Record<string, 'informative' | 'warning' | 'success' | 'danger' | 'subtle'> = {
  pending: 'subtle',
  queued: 'informative',
  running: 'warning',
  succeeded: 'success',
  failed: 'danger',
  cancelled: 'subtle',
};

/** A document's state with, while it is parsed, its run's progress bar and stage. */
export function ProgressCell({ status, run }: { readonly status: string; readonly run: IngestionRun | undefined }) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const live = run && (status === 'running' || status === 'queued');
  return (
    <div className={styles.cell}>
      <Badge appearance="tint" color={statusColours[status] ?? 'subtle'}>
        {t(`status.${status}`, { defaultValue: status })}
      </Badge>
      {live ? (
        <>
          <ProgressBar aria-label={t('progress')} value={Number(run.progress) / 100} />
          {run.stage ? <Text size={200}>{t(`stage.${run.stage}`, { defaultValue: run.stage })}</Text> : null}
        </>
      ) : null}
    </div>
  );
}

/** Follows a dataset's progress stream while it is shown; renders nothing. */
export function EventStreamSubscription({
  dataset,
  onRun,
}: {
  readonly dataset: string;
  readonly onRun?: (run: IngestionRun) => void;
}) {
  useDatasetEvents(dataset, onRun);
  return null;
}
