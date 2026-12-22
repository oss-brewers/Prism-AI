import type { components } from '@prismrag/client';

import { api, useSessionStore } from './client';
import { useApiMutation, useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type FolderContents = Schemas['FolderContents'];
export type StoredFile = Schemas['FileDto'];
export type Folder = Schemas['FolderDto'];

function useWorkspace() {
  return useSessionStore((state) => state.workspace);
}

/** The keys of the file manager's server state. */
export const fileKeys = {
  all: (workspace: string | undefined) => ['files', workspace ?? 'personal'] as const,
  folder: (workspace: string | undefined, folder: string | undefined, search: string) =>
    ['files', workspace ?? 'personal', folder ?? 'root', search] as const,
};

/** A folder's contents, or the items whose names hold the search (FR-FILE-005). */
export function useFolder(folder: string | undefined, search: string) {
  const workspace = useWorkspace();
  return useApiQuery<FolderContents | undefined>(
    fileKeys.folder(workspace, folder, search),
    async () =>
      (
        await api.GET('/api/v1/files', {
          params: { query: { ...(folder ? { folderId: folder } : {}), ...(search ? { search } : {}) } },
        })
      ).data,
  );
}

function useInvalidation() {
  const workspace = useWorkspace();
  return [fileKeys.all(workspace)] as const;
}

/** Makes a folder (FR-FILE-001). */
export function useCreateFolder() {
  return useApiMutation(
    async (request: Schemas['CreateFolderRequest']) => (await api.POST('/api/v1/folders', { body: request })).data,
    useInvalidation(),
  );
}

/** Renames a file or a folder (FR-FILE-001). */
export function useRename() {
  return useApiMutation(async ({ kind, id, name }: { kind: 'file' | 'folder'; id: string; name: string }) => {
    if (kind === 'file') {
      return (await api.PATCH('/api/v1/files/{fileId}', { params: { path: { fileId: id } }, body: { name } })).data;
    }

    return (await api.PATCH('/api/v1/folders/{folderId}', { params: { path: { folderId: id } }, body: { name } })).data;
  }, useInvalidation());
}

/** Moves files and folders (FR-FILE-005). */
export function useMoveItems() {
  return useApiMutation(
    async (request: Schemas['MoveItemsRequest']) => (await api.POST('/api/v1/files:move', { body: request })).data,
    useInvalidation(),
  );
}

/** Deletes files and folders (FR-FILE-005, 006). */
export function useDeleteItems() {
  return useApiMutation(
    async (request: Schemas['DeleteItemsRequest']) => (await api.POST('/api/v1/files:delete', { body: request })).data,
    useInvalidation(),
  );
}

/** Links files to datasets (FR-FILE-003). */
export function useLinkFiles() {
  return useApiMutation(
    async (request: Schemas['LinkFilesRequest']) => (await api.POST('/api/v1/files:link', { body: request })).data,
    useInvalidation(),
  );
}

/** Imports a URL as a file (FR-ING-001). */
export function useImportUrl() {
  return useApiMutation(
    async (request: Schemas['ImportUrlRequest']) => (await api.POST('/api/v1/files:import', { body: request })).data,
    useInvalidation(),
  );
}

/**
 * Uploads files to a folder (FR-FILE-001); a file picked from a folder keeps its path, so that the folders are made
 * as the upload had them.
 */
export function useUploadFiles(folder: string | undefined) {
  return useApiMutation(async (files: readonly File[]) => {
    const body = new FormData();
    for (const file of files) {
      const path = (file as File & { webkitRelativePath?: string }).webkitRelativePath;
      body.append('files', file, path && path.length > 0 ? path : file.name);
    }

    return (
      await api.POST('/api/v1/files', {
        params: { query: folder ? { folderId: folder } : {} },
        body: body as unknown as never,
        bodySerializer: (value: unknown) => value as FormData,
      })
    ).data;
  }, useInvalidation());
}

/** The address of a file's content, to download it. */
export function contentAddress(file: string): string {
  return `/api/v1/files/${file}/content`;
}

/** The address of a file's preview (FR-FILE-007). */
export function previewAddress(file: string): string {
  return `/api/v1/files/${file}/preview`;
}
