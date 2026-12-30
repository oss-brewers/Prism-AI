// The Design module's answers (T5.6) as the client's types have them: the generated schema types a number as text or a number (the server
// reads either), and a missing value as null; the canvas and the lists take numbers and leave a missing value out.
import type { components } from './schema.gen';
import type { Design, DesignDocument, DraftSaved, Finding, GalleryTemplate, Publication, Release, Solution, ValidationResult, Version } from './pending';

type Schemas = components['schemas'];

export function asSolution(s: Schemas['SolutionView']): Solution {
  return {
    id: s.id, slug: s.slug, name: s.name, designs: Number(s.designs), apps: Number(s.apps), updatedAt: s.updatedAt, updatedBy: s.updatedBy,
    ...(s.description ? { description: s.description } : {}),
  };
}

export function asGalleryTemplate(g: Schemas['GalleryTemplateView']): GalleryTemplate {
  return {
    id: g.id, name: g.name, kind: g.kind, description: g.description, document: g.document as unknown as DesignDocument,
    category: g.category ?? 'general', source: g.source ?? 'studio', requires: [...(g.requires ?? [])],
    designs: (g.designs ?? []).map((d) => ({ slug: d.slug, kind: d.kind, name: d.name })),
    asks: { models: [...(g.asks?.models ?? [])], bindings: [...(g.asks?.bindings ?? [])] },
  };
}

export function asDesign(d: Schemas['DesignView']): Design {
  return {
    id: d.id, slug: d.slug, name: d.name, kind: d.kind, solution: d.solution, draftRevision: Number(d.draftRevision), updatedAt: d.updatedAt, updatedBy: d.updatedBy,
    ...(d.latestVersion !== null && d.latestVersion !== undefined ? { latestVersion: Number(d.latestVersion) } : {}),
    ...(d.activeVersion !== null && d.activeVersion !== undefined ? { activeVersion: Number(d.activeVersion) } : {}),
  };
}

export function asFinding(f: Schemas['FindingView']): Finding {
  return {
    code: f.code, severity: f.severity as Finding['severity'], message: f.message,
    ...(f.nodeId ? { nodeId: f.nodeId } : {}), ...(f.pointer !== null && f.pointer !== undefined ? { pointer: f.pointer } : {}),
    ...(f.fix ? { fix: f.fix } : {}), ...(f.relatedNodeId ? { relatedNodeId: f.relatedNodeId } : {}),
    ...(f.arguments ? { arguments: f.arguments } : {}),
  };
}

export function asValidation(v: Schemas['ValidationResultView']): ValidationResult {
  return {
    forHash: v.forHash, passesRun: v.passesRun.map(Number),
    counts: { error: Number(v.counts.error), warning: Number(v.counts.warning), info: Number(v.counts.info) },
    findings: v.findings.map(asFinding),
  };
}

export function asSaved(s: Schemas['DraftSavedView']): DraftSaved {
  return { revision: Number(s.revision), documentHash: s.documentHash, updatedAt: s.updatedAt };
}

export function asVersion(v: Schemas['DesignVersionView'] | Schemas['VersionView']): Version {
  return {
    id: v.id, number: Number(v.number), documentHash: v.documentHash, publishedAt: v.publishedAt, publishedBy: v.publishedBy,
    ...(v.notes ? { notes: v.notes } : {}),
  };
}

export function asRelease(r: Schemas['SolutionReleaseView']): Release {
  return {
    id: r.id, number: Number(r.number), publishedAt: r.publishedAt, publishedBy: r.publishedBy,
    publications: r.publications.map((p) => ({ design: p.design, version: Number(p.version) })),
    ...(r.notes ? { notes: r.notes } : {}),
  };
}

export function asPublication(p: Schemas['PublicationView']): Publication {
  return {
    version: asVersion(p.version), unchanged: p.unchanged, entry: p.entry, artefacts: p.artefacts,
    pins: (p.pins ?? {}) as Record<string, unknown>,
    warnings: p.warnings.map((w) => ({
      code: w.code, severity: w.severity as Finding['severity'], message: w.message,
      ...(w.nodeId ? { nodeId: w.nodeId } : {}), ...(w.pointer !== null && w.pointer !== undefined ? { pointer: w.pointer } : {}),
    })),
    liveIn: p.liveIn,
    ...(p.live ? { live: p.live.map((l) => ({ app: l.app, version: Number(l.version), ...(l.from !== null && l.from !== undefined ? { from: Number(l.from) } : {}) })) } : {}),
  };
}

/** A publication that waits for a second person in the inbox (T6.6): the answer of 202. */
export interface PendingPublication {
  pending: string;
}

export function asPublicationOrPending(status: number, data: Schemas['PublicationView'] | Schemas['PendingChange']): Publication | PendingPublication {
  return status === 202 ? { pending: (data as Schemas['PendingChange']).id } : asPublication(data as Schemas['PublicationView']);
}

