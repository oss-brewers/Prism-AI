// The Apps module's answers (T9.3) as the client's types have them: the generated schema types a number as text or a number (the server reads
// either), and a missing value as null; the screens take numbers and leave a missing value out.
import type { components } from './schema.gen';
import type { App, DesignKind, Person } from './pending';

type Schemas = components['schemas'];

/** An app with its live version, its design's latest version and whether they differ. */
export function asApp(a: Schemas['AppInfoView']): App & { latestVersion?: number; differs: boolean; access: string } {
  return {
    id: a.id, slug: a.slug, name: a.name, kind: a.kind as App['kind'], enabled: a.enabled, updatedAt: a.updatedAt, etag: a.etag, differs: a.differs, access: a.access,
    design: { id: a.design.id, slug: a.design.slug, kind: a.design.kind as DesignKind, solution: a.design.solution },
    ...(a.liveVersion !== null && a.liveVersion !== undefined ? { liveVersion: Number(a.liveVersion) } : {}),
    ...(a.latestVersion !== null && a.latestVersion !== undefined ? { latestVersion: Number(a.latestVersion) } : {}),
  };
}

/** A change of an app's live version, as the history lists it. */
export interface LiveChange {
  id: string;
  version: number;
  from?: number;
  at: string;
  by: Person;
  approvedBy?: Person;
  reason?: string;
}

export function asLiveChange(h: Schemas['LiveHistoryView']): LiveChange {
  return {
    id: h.id, version: Number(h.version), at: h.at, by: h.by,
    ...(h.from !== null && h.from !== undefined ? { from: Number(h.from) } : {}),
    ...(h.approvedBy ? { approvedBy: h.approvedBy } : {}),
    ...(h.reason ? { reason: h.reason } : {}),
  };
}
