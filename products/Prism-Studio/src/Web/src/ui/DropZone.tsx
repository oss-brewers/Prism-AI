// Dropping files (design 12, section 5.7; L10, section 7). A drop zone appears only while files are dragged over the window, says what will
// happen ("Drop to import 3 operations from orders.yaml"), and refuses a wrong type before release; beside it, always, a Browse button.
import { Button, makeStyles, mergeClasses, Text, tokens } from '@fluentui/react-components';
import { ArrowUploadRegular, FolderOpenRegular, ProhibitedRegular } from '@fluentui/react-icons';
import { useRef, useState, useSyncExternalStore, type DragEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { formatBytes } from '@/lib/format';

// ---- Files over the window: one counter of dragenter and dragleave, shared by every zone. -------------------------------------------------

let depth = 0;
const listeners = new Set<() => void>();
let installed = false;

function hasFiles(e: globalThis.DragEvent): boolean {
  return Array.from(e.dataTransfer?.types ?? []).includes('Files');
}

function notify(next: number) {
  if (next === depth) return;
  depth = next;
  for (const l of listeners) l();
}

function install() {
  if (installed) return;
  installed = true;
  window.addEventListener('dragenter', (e) => { if (hasFiles(e)) notify(depth + 1); });
  window.addEventListener('dragleave', (e) => { if (hasFiles(e)) notify(Math.max(0, depth - 1)); });
  window.addEventListener('drop', () => notify(0));
  window.addEventListener('dragend', () => notify(0));
  // A drop outside every zone must not open the file in the tab.
  window.addEventListener('dragover', (e) => { if (hasFiles(e)) e.preventDefault(); });
  window.addEventListener('drop', (e) => { if (hasFiles(e)) e.preventDefault(); });
}

/** True while files are dragged over the window. */
export function useWindowFileDrag(): boolean {
  return useSyncExternalStore(
    (onChange) => {
      install();
      listeners.add(onChange);
      return () => listeners.delete(onChange);
    },
    () => depth > 0,
    () => false,
  );
}

/** For tests: forget a drag the test did not finish. */
export function resetWindowFileDrag(): void {
  notify(0);
}

// ---- The zone ---------------------------------------------------------------------------------------------------------------------------

const useStyles = makeStyles({
  root: { display: 'grid', gap: tokens.spacingVerticalS, justifyItems: 'start' },
  zone: {
    display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, width: '100%', boxSizing: 'border-box', minHeight: '72px',
    padding: tokens.spacingHorizontalL, borderRadius: tokens.borderRadiusLarge, border: `2px dashed ${tokens.colorBrandStroke1}`,
    backgroundColor: tokens.colorBrandBackground2,
  },
  over: { border: `2px solid ${tokens.colorBrandStroke1}`, backgroundColor: tokens.colorBrandBackground2Hover },
  refused: { border: `2px dashed ${tokens.colorPaletteRedBorder2}`, backgroundColor: tokens.colorPaletteRedBackground1 },
  icon: { fontSize: '24px' },
  error: { color: tokens.colorPaletteRedForeground1 },
});

export interface DropZoneProps {
  /** MIME types (`application/json`, `image/*`) and extensions (`.yaml`). */
  accept: readonly string[];
  maxBytes?: number;
  multiple?: boolean;
  /** What dropping will do, for the files being dragged ("Drop to import 3 files"). */
  describe: (count: number) => string;
  onFiles: (files: File[]) => void;
  /** The Browse button's text, when "Browse" is not enough ("Choose a file to import"). */
  browseLabel?: string;
  disabled?: boolean;
}

function accepts(accept: readonly string[], type: string, name?: string): boolean {
  if (accept.length === 0) return true;
  const lower = name?.toLowerCase();
  return accept.some((a) => {
    if (a.startsWith('.')) return lower !== undefined && lower.endsWith(a.toLowerCase());
    if (a.endsWith('/*')) return type.startsWith(a.slice(0, -1));
    return type === a;
  });
}

/** During a drag only types are known, and a type may be empty (a YAML file): an empty type is decided on drop. */
function verdictWhileDragging(e: DragEvent, accept: readonly string[], multiple: boolean): { count: number; refused: boolean } {
  const files = Array.from(e.dataTransfer.items ?? []).filter((i) => i.kind === 'file');
  const count = files.length;
  // Only rules by type can refuse while dragging; a rule by extension waits for the name, which the drop gives.
  const byTypeOnly = accept.length > 0 && accept.every((a) => !a.startsWith('.'));
  const typesRefused = byTypeOnly && files.some((f) => f.type !== '' && !accepts(accept, f.type));
  return { count, refused: (!multiple && count > 1) || typesRefused };
}

export function DropZone({ accept, maxBytes, multiple = false, describe, onFiles, browseLabel, disabled = false }: DropZoneProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const dragging = useWindowFileDrag();
  const input = useRef<HTMLInputElement>(null);
  const [over, setOver] = useState<{ count: number; refused: boolean } | null>(null);
  const [problem, setProblem] = useState<string | null>(null);

  const take = (list: FileList | null) => {
    const files = Array.from(list ?? []);
    if (files.length === 0) return;
    if (!multiple && files.length > 1) { setProblem(t('drop.onlyOne')); return; }
    const wrong = files.find((f) => !accepts(accept, f.type, f.name));
    if (wrong) { setProblem(t('drop.wrongType', { name: wrong.name, types: accept.join(', ') })); return; }
    const large = maxBytes === undefined ? undefined : files.find((f) => f.size > maxBytes);
    if (large && maxBytes !== undefined) { setProblem(t('drop.tooLarge', { name: large.name, size: formatBytes(maxBytes) })); return; }
    setProblem(null);
    onFiles(files);
  };

  return (
    <div className={styles.root}>
      {dragging && !disabled && (
        <div
          className={mergeClasses(styles.zone, over !== null && !over.refused && styles.over, over?.refused === true && styles.refused)}
          role="region"
          aria-label={over?.refused ? t('drop.refused') : describe(over?.count ?? 1)}
          data-drop-state={over === null ? 'ready' : over.refused ? 'refused' : 'over'}
          onDragEnter={(e) => { e.preventDefault(); setOver(verdictWhileDragging(e, accept, multiple)); }}
          onDragOver={(e) => {
            e.preventDefault();
            const verdict = verdictWhileDragging(e, accept, multiple);
            e.dataTransfer.dropEffect = verdict.refused ? 'none' : 'copy';
            if (verdict.refused !== over?.refused || verdict.count !== over?.count) setOver(verdict);
          }}
          onDragLeave={() => setOver(null)}
          onDrop={(e) => {
            e.preventDefault();
            e.stopPropagation();
            setOver(null);
            notify(0);
            take(e.dataTransfer.files);
          }}
        >
          {over?.refused ? <ProhibitedRegular className={styles.icon} aria-hidden /> : <ArrowUploadRegular className={styles.icon} aria-hidden />}
          <Text weight="semibold">{over?.refused ? t('drop.refused') : describe(over?.count ?? 1)}</Text>
        </div>
      )}
      <Button icon={<FolderOpenRegular />} onClick={() => input.current?.click()} disabled={disabled}>{browseLabel ?? t('drop.browse')}</Button>
      <input ref={input} type="file" hidden multiple={multiple} accept={accept.join(',')} aria-hidden tabIndex={-1}
        onChange={(e) => { take(e.currentTarget.files); e.currentTarget.value = ''; }} />
      {problem !== null && <Text className={styles.error} role="alert">{problem}</Text>}
    </div>
  );
}
