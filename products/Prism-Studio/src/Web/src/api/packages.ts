// Packages (T12.1; design 04, section 10): a solution's, and the whole workspace's for moving a workspace between deployments. An export
// answers its file within the request, in base64 in the operation's result; an import takes the file in base64 with a mapping of what the
// package names (model targets, credentials and secrets, context bindings) to what the target has, and answers `studio.import.unmapped` with
// every thing it cannot find, one field error each, named `kind:name`.
import { ApiError } from './problems';
import type { components } from './schema.gen';

export type PackageMapping = components['schemas']['PackageMapping'];

/** A package as a file, in an export's result. */
export interface PackageFile {
  fileName: string;
  contentType: string;
  blob: string;
  sizeBytes?: number | string;
}

/** What an import made: the solutions, their designs as `solution/design` (each a draft), and the catalogue items made and kept. */
export interface ImportResult {
  solution?: string | null;
  solutions: string[];
  designs: string[];
  catalogue: { created: string[]; kept: string[] };
}

export const unmappedCode = 'studio.import.unmapped';

export type MissingKind = 'model' | 'credential' | 'binding' | 'capability' | 'tool-source' | 'guardrail';

/** A thing the package needs and the workspace lacks. One that can be mapped (a model, a credential) takes the workspace's own name for it. */
export interface Missing {
  kind: MissingKind | 'other';
  name: string;
  /** Whether a mapping can answer it; the rest the deployment does not offer, and no mapping helps. */
  mappable: boolean;
  message: string;
}

const kinds: readonly MissingKind[] = ['model', 'credential', 'binding', 'capability', 'tool-source', 'guardrail'];

/** The package's file of an export's operation, when it holds one. */
export function fileOf(result: unknown): PackageFile | undefined {
  const file = result as Partial<PackageFile> | null | undefined;
  return file && typeof file.blob === 'string' && typeof file.fileName === 'string'
    ? { fileName: file.fileName, contentType: file.contentType ?? 'application/zip', blob: file.blob, ...(file.sizeBytes === undefined ? {} : { sizeBytes: file.sizeBytes }) }
    : undefined;
}

/** What an import's operation made, with every list present. */
export function importResultOf(result: unknown): ImportResult {
  const made = (result ?? {}) as Partial<ImportResult>;
  return {
    solution: made.solution ?? null, solutions: made.solutions ?? (made.solution ? [made.solution] : []), designs: made.designs ?? [],
    catalogue: { created: made.catalogue?.created ?? [], kept: made.catalogue?.kept ?? [] },
  };
}

/** What a refused import names as missing; empty for any other failure. */
export function missingOf(error: unknown): Missing[] {
  if (!(error instanceof ApiError) || error.code !== unmappedCode) return [];
  return (error.problem.errors ?? []).map((e) => {
    const at = e.field.indexOf(':');
    const kind = at < 0 ? undefined : kinds.find((k) => k === e.field.slice(0, at));
    return {
      kind: kind ?? 'other', name: at < 0 ? e.field : e.field.slice(at + 1), message: e.message,
      mappable: (kind === 'model' || kind === 'credential') && e.code !== 'missing',
    };
  });
}

/** The mapping of the choices made, by the missing thing's `kind:name`; nothing for a choice left empty. */
export function mappingFor(missing: readonly Missing[], chosen: Readonly<Record<string, string>>): PackageMapping | undefined {
  const of = (kind: MissingKind) => Object.fromEntries(missing.filter((m) => m.kind === kind && (chosen[`${kind}:${m.name}`] ?? '').trim() !== '')
    .map((m) => [m.name, chosen[`${kind}:${m.name}`]!.trim()]));
  const models = of('model');
  const credentials = of('credential');
  const mapping: PackageMapping = {
    ...(Object.keys(models).length > 0 ? { models } : {}),
    ...(Object.keys(credentials).length > 0 ? { credentials } : {}),
  };
  return Object.keys(mapping).length > 0 ? mapping : undefined;
}

/** A file's bytes in base64, as an import takes them. */
export function readAsBase64(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result).replace(/^data:[^,]*,/, ''));
    reader.onerror = () => reject(reader.error ?? new Error('The file could not be read.'));
    reader.readAsDataURL(file);
  });
}

/** A package's bytes, from its base64. */
export function bytesOf(file: PackageFile): Blob {
  return new Blob([Uint8Array.from(atob(file.blob), (c) => c.charCodeAt(0))], { type: file.contentType });
}
