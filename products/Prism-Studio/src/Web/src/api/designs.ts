// The Design module's answers (T5.6) as the client's types have them: the generated schema types a number as text or a number (the server
// reads either), and a missing value as null; the canvas and the lists take numbers and leave a missing value out.
import type { components } from './schema.gen';
import type { Design, DraftSaved, Finding, Publication, Solution, ValidationResult, Version } from './pending';

type Schemas = components['schemas'];

export function asSolution(s: Schemas['SolutionView']): Solution {
  return {
    id: s.id, slug: s.slug, name: s.name, designs: Number(s.designs), apps: Number(s.apps), updatedAt: s.updatedAt, updatedBy: s.updatedBy,
    ...(s.description ? { description: s.description } : {}),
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

export function asPublication(p: Schemas['PublicationView']): Publication {
  return {
    version: asVersion(p.version), unchanged: p.unchanged, entry: p.entry, artefacts: p.artefacts,
    pins: (p.pins ?? {}) as Record<string, unknown>,
    warnings: p.warnings.map((w) => ({
      code: w.code, severity: w.severity as Finding['severity'], message: w.message,
      ...(w.nodeId ? { nodeId: w.nodeId } : {}), ...(w.pointer !== null && w.pointer !== undefined ? { pointer: w.pointer } : {}),
    })),
    liveIn: p.liveIn,
  };
}

/** A publication that waits for a second person in the inbox (T6.6): the answer of 202. */
export interface PendingPublication {
  pending: string;
}

export function asPublicationOrPending(status: number, data: Schemas['PublicationView'] | Schemas['PendingChange']): Publication | PendingPublication {
  return status === 202 ? { pending: (data as Schemas['PendingChange']).id } : asPublication(data as Schemas['PublicationView']);
}

