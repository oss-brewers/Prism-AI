import {
  Breadcrumb,
  BreadcrumbButton,
  BreadcrumbDivider,
  BreadcrumbItem,
  Button,
  Checkbox,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Dropdown,
  Field,
  Input,
  Option,
  Spinner,
  Text,
  Title2,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { Fragment, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { api } from '@/api/client';
import { useDatasets } from '@/api/datasets';
import {
  useCreateFolder,
  useDeleteItems,
  useFolder,
  useImportUrl,
  useLinkFiles,
  useMoveItems,
  useRename,
  useUploadFiles,
  type Folder,
  type StoredFile,
} from '@/api/files';
import { messageOf } from '@/api/hooks';
import { ConfirmDialog, DataGrid, EmptyState, ErrorState } from '@/components';
import { UploadDropZone } from '@/components/ingestion';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  row: { display: 'flex', columnGap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap' },
  split: { display: 'grid', gridTemplateColumns: 'minmax(0, 2fr) minmax(280px, 1fr)', gap: tokens.spacingHorizontalL },
  preview: {
    width: '100%',
    minHeight: '420px',
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground1,
  },
  image: { maxWidth: '100%' },
});

/** An item of the browser: a folder or a file. */
type Item = { kind: 'folder'; folder: Folder } | { kind: 'file'; file: StoredFile };

/** The size of a file for people. */
export function sizeOf(bytes: number): string {
  if (bytes < 1024) return `${String(bytes)} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

/** How a file's preview is shown: in a frame that runs nothing, as an image, as audio or video, or not at all. */
export function previewKind(mediaType: string): 'frame' | 'image' | 'audio' | 'video' | 'none' {
  const type = mediaType.split(';')[0]?.trim().toLowerCase() ?? '';
  if (type.startsWith('image/') && type !== 'image/svg+xml') return 'image';
  if (type.startsWith('audio/')) return 'audio';
  if (type.startsWith('video/')) return 'video';
  if (
    type === 'application/pdf' ||
    type.startsWith('text/') ||
    type === 'application/json' ||
    type.includes('officedocument') ||
    type.includes('opendocument') ||
    type === 'application/xhtml+xml' ||
    type === 'image/svg+xml' ||
    type === 'message/rfc822' ||
    type === 'application/epub+zip'
  ) {
    return 'frame';
  }

  return 'none';
}

/**
 * The workspace's file manager (FR-FILE-001…007, FR-ING-001): the folders and files of a folder with the breadcrumbs to
 * it, a search by name, folders made, files dropped or chosen (a folder too, which keeps its tree) or imported from a URL,
 * items renamed, moved and deleted, files linked to datasets, and a preview of the file chosen.
 */
export function FileBrowserPage() {
  const { t } = useTranslation('files');
  const styles = useStyles();
  const [folder, setFolder] = useState<string>();
  const [search, setSearch] = useState('');
  const [applied, setApplied] = useState('');
  const [chosen, setChosen] = useState<readonly string[]>([]);
  const [previewed, setPreviewed] = useState<StoredFile>();
  const [newFolder, setNewFolder] = useState('');
  const [url, setUrl] = useState('');
  const [deleting, setDeleting] = useState(false);
  const [moving, setMoving] = useState(false);
  const [linking, setLinking] = useState(false);
  const [renaming, setRenaming] = useState<{ kind: 'file' | 'folder'; id: string; name: string }>();
  const folderInput = useRef<HTMLInputElement>(null);
  const contents = useFolder(folder, applied);
  const create = useCreateFolder();
  const upload = useUploadFiles(folder);
  const remove = useDeleteItems();
  const move = useMoveItems();
  const rename = useRename();
  const importUrl = useImportUrl();

  useEffect(() => {
    // Picking a folder in the browser's dialog needs the non-standard attribute, which React does not know.
    folderInput.current?.setAttribute('webkitdirectory', '');
  }, []);

  const items: Item[] = [
    ...(contents.data?.folders ?? []).map((item): Item => ({ kind: 'folder', folder: item })),
    ...(contents.data?.files ?? []).map((item): Item => ({ kind: 'file', file: item })),
  ];
  const idOf = (item: Item) => (item.kind === 'folder' ? item.folder.id : item.file.id);
  const chosenFolders = (contents.data?.folders ?? [])
    .filter((item) => chosen.includes(item.id))
    .map((item) => item.id);
  const chosenFiles = (contents.data?.files ?? []).filter((item) => chosen.includes(item.id)).map((item) => item.id);
  const open = (target: string | undefined) => {
    setFolder(target);
    setApplied('');
    setSearch('');
    setChosen([]);
  };
  const error = create.error ?? upload.error ?? remove.error ?? move.error ?? rename.error ?? importUrl.error;

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('title')}</Title2>
      <Breadcrumb aria-label={t('breadcrumbs')}>
        <BreadcrumbItem>
          <BreadcrumbButton
            onClick={() => {
              open(undefined);
            }}
          >
            {t('root')}
          </BreadcrumbButton>
        </BreadcrumbItem>
        {(contents.data?.breadcrumbs ?? []).map((crumb) => (
          <Fragment key={crumb.id}>
            <BreadcrumbDivider />
            <BreadcrumbItem>
              <BreadcrumbButton
                current={crumb.id === folder}
                onClick={() => {
                  open(crumb.id);
                }}
              >
                {crumb.name}
              </BreadcrumbButton>
            </BreadcrumbItem>
          </Fragment>
        ))}
      </Breadcrumb>
      <form
        className={styles.row}
        role="search"
        onSubmit={(event) => {
          event.preventDefault();
          setApplied(search.trim());
        }}
      >
        <Field label={t('search')}>
          <Input
            value={search}
            onChange={(_, data) => {
              setSearch(data.value);
            }}
          />
        </Field>
        <Button type="submit">{t('find')}</Button>
      </form>
      <div className={styles.row}>
        <form
          className={styles.row}
          onSubmit={(event) => {
            event.preventDefault();
            create.mutate(
              { name: newFolder.trim(), parentId: folder ?? null },
              {
                onSuccess: () => {
                  setNewFolder('');
                },
              },
            );
          }}
        >
          <Field label={t('newFolder')}>
            <Input
              value={newFolder}
              onChange={(_, data) => {
                setNewFolder(data.value);
              }}
            />
          </Field>
          <Button type="submit" disabled={newFolder.trim().length === 0}>
            {t('create')}
          </Button>
        </form>
        <Button
          onClick={() => {
            folderInput.current?.click();
          }}
        >
          {t('uploadFolder')}
        </Button>
        <input
          ref={folderInput}
          type="file"
          multiple
          hidden
          aria-label={t('uploadFolder')}
          onChange={(event) => {
            const files = [...(event.target.files ?? [])];
            if (files.length > 0) upload.mutate(files);
          }}
        />
        <form
          className={styles.row}
          onSubmit={(event) => {
            event.preventDefault();
            importUrl.mutate(
              { url: url.trim(), folderId: folder ?? null, autoParse: false },
              {
                onSuccess: () => {
                  setUrl('');
                },
              },
            );
          }}
        >
          <Field label={t('importUrl')}>
            <Input
              type="url"
              value={url}
              onChange={(_, data) => {
                setUrl(data.value);
              }}
            />
          </Field>
          <Button type="submit" disabled={url.trim().length === 0}>
            {t('import')}
          </Button>
        </form>
      </div>
      <UploadDropZone
        busy={upload.isPending}
        progress={[]}
        onFiles={(files) => {
          upload.mutate(files);
        }}
      />
      <div className={styles.row} role="toolbar" aria-label={t('actions')}>
        <Text>{t('chosen', { count: chosen.length })}</Text>
        <Button
          disabled={chosen.length === 0}
          onClick={() => {
            setMoving(true);
          }}
        >
          {t('move')}
        </Button>
        <Button
          disabled={chosenFiles.length === 0}
          onClick={() => {
            setLinking(true);
          }}
        >
          {t('link')}
        </Button>
        <Button
          disabled={chosen.length === 0}
          onClick={() => {
            setDeleting(true);
          }}
        >
          {t('delete')}
        </Button>
      </div>
      {error ? <Text role="alert">{messageOf(error)}</Text> : null}
      {remove.data && remove.data.failures.length > 0 ? (
        <Text role="alert">{t('failures', { count: remove.data.failures.length })}</Text>
      ) : null}
      <div className={styles.split}>
        <section aria-label={t('contents')}>
          {contents.isPending ? <Spinner label={t('loading')} /> : null}
          {contents.error ? <ErrorState title={t('failed')} message={messageOf(contents.error)} /> : null}
          {contents.data && items.length === 0 ? <EmptyState title={applied ? t('noResults') : t('empty')} /> : null}
          {items.length > 0 ? (
            <DataGrid<Item>
              label={t('contents')}
              items={items}
              rowKey={idOf}
              columns={[
                {
                  key: 'choose',
                  header: t('choose'),
                  render: (item) => {
                    const name = item.kind === 'folder' ? item.folder.name : item.file.name;
                    return (
                      <Checkbox
                        aria-label={t('chooseItem', { name })}
                        checked={chosen.includes(idOf(item))}
                        onChange={(_, data) => {
                          setChosen((list) =>
                            data.checked === true ? [...list, idOf(item)] : list.filter((id) => id !== idOf(item)),
                          );
                        }}
                      />
                    );
                  },
                },
                {
                  key: 'name',
                  header: t('name'),
                  render: (item) =>
                    item.kind === 'folder' ? (
                      <Button
                        appearance="transparent"
                        onClick={() => {
                          open(item.folder.id);
                        }}
                      >
                        {t('folderNamed', { name: item.folder.name })}
                      </Button>
                    ) : (
                      <Button
                        appearance="transparent"
                        onClick={() => {
                          setPreviewed(item.file);
                        }}
                      >
                        {item.file.name}
                      </Button>
                    ),
                },
                {
                  key: 'size',
                  header: t('size'),
                  render: (item) => (item.kind === 'file' ? sizeOf(Number(item.file.sizeBytes)) : ''),
                },
                {
                  key: 'links',
                  header: t('links'),
                  render: (item) => (item.kind === 'file' ? String(item.file.links.length) : ''),
                },
                {
                  key: 'rename',
                  header: t('rename'),
                  render: (item) => (
                    <Button
                      onClick={() => {
                        setRenaming(
                          item.kind === 'folder'
                            ? { kind: 'folder', id: item.folder.id, name: item.folder.name }
                            : { kind: 'file', id: item.file.id, name: item.file.name },
                        );
                      }}
                    >
                      {t('rename')}
                    </Button>
                  ),
                },
              ]}
            />
          ) : null}
        </section>
        <section aria-label={t('preview')}>
          <Title3 as="h2">{t('preview')}</Title3>
          {previewed ? <FilePreview file={previewed} /> : <Text>{t('choosePreview')}</Text>}
        </section>
      </div>
      {renaming ? (
        <Dialog
          open
          onOpenChange={(_, data) => {
            if (!data.open) setRenaming(undefined);
          }}
        >
          <DialogSurface>
            <DialogBody>
              <DialogTitle>{t('rename')}</DialogTitle>
              <DialogContent>
                <Field label={t('name')}>
                  <Input
                    value={renaming.name}
                    onChange={(_, data) => {
                      setRenaming({ ...renaming, name: data.value });
                    }}
                  />
                </Field>
              </DialogContent>
              <DialogActions>
                <Button
                  onClick={() => {
                    setRenaming(undefined);
                  }}
                >
                  {t('cancel')}
                </Button>
                <Button
                  appearance="primary"
                  onClick={() => {
                    rename.mutate(renaming, {
                      onSuccess: () => {
                        setRenaming(undefined);
                      },
                    });
                  }}
                >
                  {t('rename')}
                </Button>
              </DialogActions>
            </DialogBody>
          </DialogSurface>
        </Dialog>
      ) : null}
      {moving ? (
        <MoveDialog
          folders={(contents.data?.folders ?? []).filter((item) => !chosen.includes(item.id))}
          parent={contents.data?.breadcrumbs.at(-2)?.id}
          inFolder={folder !== undefined}
          onClose={() => {
            setMoving(false);
          }}
          onMove={(target) => {
            move.mutate(
              { fileIds: chosenFiles, folderIds: chosenFolders, targetFolderId: target ?? null },
              {
                onSuccess: () => {
                  setChosen([]);
                },
              },
            );
            setMoving(false);
          }}
        />
      ) : null}
      {linking ? (
        <LinkDialog
          files={chosenFiles}
          onClose={() => {
            setLinking(false);
          }}
        />
      ) : null}
      <ConfirmDialog
        open={deleting}
        title={t('deleteTitle')}
        message={t('deleteMessage', { count: chosen.length })}
        confirmLabel={t('delete')}
        onConfirm={() => {
          remove.mutate(
            { fileIds: chosenFiles, folderIds: chosenFolders },
            {
              onSuccess: () => {
                setChosen([]);
              },
            },
          );
          setDeleting(false);
        }}
        onCancel={() => {
          setDeleting(false);
        }}
      />
    </main>
  );
}

/** The preview of a file (FR-FILE-007), read through the API and shown from memory, a page in a frame that runs nothing. */
function FilePreview({ file }: { readonly file: StoredFile }) {
  const { t } = useTranslation('files');
  const styles = useStyles();
  const [address, setAddress] = useState<string>();
  const [failed, setFailed] = useState<string>();
  const kind = previewKind(file.mediaType);

  useEffect(() => {
    if (kind === 'none') return;
    let made: string | undefined;
    const state = { cancelled: false };
    setAddress(undefined);
    setFailed(undefined);
    void (async () => {
      const { data, error } = await api.GET('/api/v1/files/{fileId}/preview', {
        params: { path: { fileId: file.id } },
        parseAs: 'blob',
      });
      if (state.cancelled) return;
      if (!data) {
        setFailed(messageOf(error));
        return;
      }

      made = URL.createObjectURL(data);
      setAddress(made);
    })();
    return () => {
      state.cancelled = true;
      if (made) URL.revokeObjectURL(made);
    };
  }, [file.id, kind, t]);

  if (kind === 'none') return <Text>{t('noPreview')}</Text>;
  if (failed) return <Text role="alert">{failed}</Text>;
  if (!address) return <Spinner label={t('loading')} />;
  switch (kind) {
    case 'image':
      return <img className={styles.image} src={address} alt={file.name} />;
    case 'audio':
      return (
        <audio controls src={address} aria-label={file.name}>
          <track kind="captions" />
        </audio>
      );
    case 'video':
      return (
        <video className={styles.image} controls src={address} aria-label={file.name}>
          <track kind="captions" />
        </video>
      );
    default:
      return <iframe className={styles.preview} title={t('previewOf', { name: file.name })} src={address} sandbox="" />;
  }
}

function MoveDialog({
  folders,
  parent,
  inFolder,
  onClose,
  onMove,
}: {
  readonly folders: readonly Folder[];
  readonly parent: string | undefined;
  readonly inFolder: boolean;
  readonly onClose: () => void;
  readonly onMove: (target: string | undefined) => void;
}) {
  const { t } = useTranslation('files');
  const [target, setTarget] = useState<string>('root');
  return (
    <Dialog
      open
      onOpenChange={(_, data) => {
        if (!data.open) onClose();
      }}
    >
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{t('moveTitle')}</DialogTitle>
          <DialogContent>
            <Field label={t('moveTo')}>
              <Dropdown
                value={
                  target === 'root'
                    ? t('root')
                    : target === 'parent'
                      ? t('parent')
                      : (folders.find((item) => item.id === target)?.name ?? '')
                }
                selectedOptions={[target]}
                onOptionSelect={(_, data) => {
                  setTarget(data.optionValue ?? 'root');
                }}
              >
                <Option value="root">{t('root')}</Option>
                {inFolder && parent ? <Option value="parent">{t('parent')}</Option> : null}
                {folders.map((item) => (
                  <Option key={item.id} value={item.id}>
                    {item.name}
                  </Option>
                ))}
              </Dropdown>
            </Field>
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose}>{t('cancel')}</Button>
            <Button
              appearance="primary"
              onClick={() => {
                onMove(target === 'root' ? undefined : target === 'parent' ? parent : target);
              }}
            >
              {t('move')}
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

/** Links the files chosen to datasets (FR-FILE-003): each link makes a document of the file in the dataset. */
function LinkDialog({ files, onClose }: { readonly files: readonly string[]; readonly onClose: () => void }) {
  const { t } = useTranslation('files');
  const datasets = useDatasets();
  const link = useLinkFiles();
  const [chosen, setChosen] = useState<readonly string[]>([]);
  const [autoParse, setAutoParse] = useState(true);
  return (
    <Dialog
      open
      onOpenChange={(_, data) => {
        if (!data.open) onClose();
      }}
    >
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{t('linkTitle', { count: files.length })}</DialogTitle>
          <DialogContent>
            <div role="group" aria-label={t('datasets')}>
              {(datasets.data ?? []).map((dataset) => (
                <Checkbox
                  key={dataset.id}
                  label={dataset.name}
                  checked={chosen.includes(dataset.id)}
                  onChange={(_, data) => {
                    setChosen((list) =>
                      data.checked === true ? [...list, dataset.id] : list.filter((id) => id !== dataset.id),
                    );
                  }}
                />
              ))}
            </div>
            <Checkbox
              label={t('autoParse')}
              checked={autoParse}
              onChange={(_, data) => {
                setAutoParse(data.checked === true);
              }}
            />
            {link.data ? <Text>{t('linked', { count: link.data.documents.length })}</Text> : null}
            {link.data && link.data.failures.length > 0 ? (
              <Text role="alert">{link.data.failures.map((failure) => failure.message).join(' ')}</Text>
            ) : null}
            {link.error ? <Text role="alert">{messageOf(link.error)}</Text> : null}
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose}>{t('close')}</Button>
            <Button
              appearance="primary"
              disabled={chosen.length === 0 || link.isPending}
              onClick={() => {
                link.mutate({ fileIds: [...files], datasetIds: [...chosen], autoParse });
              }}
            >
              {t('link')}
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
