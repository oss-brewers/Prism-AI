// What the canvas asks of the server beyond saving (design 12, section 6.4): test runs of the saved draft and of one node, decisions on the
// approvals a test raises, the published versions, and publication, which sets the version live in the apps named in the same call. The page
// makes one for its design; a canvas without one (a test of the editor alone) shows no Test, Versions or Publish.
import { createContext, useContext } from 'react';
import { asPublicationOrPending, asValidation, asVersion, type PendingPublication } from '@/api/designs';
import { asApp } from '@/api/apps';
import { api, buildRequest, upload } from '@/api/client';
import type { App, ChatTurn, DraftSample, Publication, ValidationResult, Version } from '@/api/pending';
import type { components } from '@/api/schema.gen';
import type { CanvasDocument } from './document';

/** An activation's answer (T10.4): what it did, or, unconfirmed, the documents each dataset would ingest again. */
export type Activation = components['schemas']['ActivationView'];
/** What changed from a version to another (T6.5): nodes and connections by id, each added, removed or changed. */
export type VersionDifference = components['schemas']['VersionDiffView'];
/** A save of the draft as its history keeps it: a save a minute, for 30 days. */
export type DraftSave = components['schemas']['DraftHistoryView'];
/** One save of the draft's history with its document, upgraded to the current schema when it was stored in an older one. */
export type DraftSaveDocument = Omit<components['schemas']['DraftHistoryEntryView'], 'document'> & { document: CanvasDocument };
/** A context layer's question through its draft's retrieval templates (T10.3), one trial for each template tried. */
export type RetrievalTrials = components['schemas']['RetrievalTrialsView'];

/** An app of the design. A gated one takes no version that no run of its evaluation sets has passed, so not one a publication has just made. */
export type DesignApp = App & { gated: boolean };

export interface DesignService {
  /** The request that streams a test run of the saved draft (L09, section 4). */
  run(body: { draftHash: string; input: ChatTurn }): () => Request;
  /** The request that streams a run of one node with the given input. */
  runNode(node: string, body: { draftHash: string; input: Record<string, unknown> }): () => Request;
  /** The request that resumes a run's events after a drop. */
  resume(runId: string, lastEventId: string | undefined): Request;
  decide(inboxId: string, decision: 'approve' | 'reject'): Promise<void>;
  validate(draftHash: string): Promise<ValidationResult>;
  versions(): Promise<Version[]>;
  version(number: number): Promise<Version & { document: CanvasDocument }>;
  /** Publishes the draft and, in the same transaction, sets the version live in the apps named (`setLive`, by slug): all of it, or nothing. */
  publish(body: { draftHash: string; notes?: string; setLive?: string[] }): Promise<Publication | PendingPublication>;
  /** The apps whose live version comes from this design, each with whether evaluation sets gate its live version. */
  apps(): Promise<DesignApp[]>;
  /** The workspace the design is in, for the context layer's forwarded routes. */
  workspace: string;
  /** A context layer's draft over one document: each stage's result (the sample pane). */
  sample(file: File, onProgress: (fraction: number) => void): Promise<DraftSample>;
  /** Makes a context layer's version current, for new documents (T10.4); every document is previewed first, then confirmed. */
  activate(version: number, reapply?: 'new-documents' | 'all-documents', confirm?: boolean): Promise<Activation>;
  /** A draft of instructions from what the builder wants and what is written so far, with the agent's model (POST /prompts:draft). */
  draft(body: { goal: string; text: string; model?: string }): Promise<string>;
  /** What changed from a version to another version (the server's difference). */
  diff(number: number, against: number): Promise<VersionDifference>;
  /** The draft's saves, newest first. */
  history(): Promise<DraftSave[]>;
  /** One save with its document; refused as not found when the history no longer keeps it. */
  historySave(revision: string): Promise<DraftSaveDocument>;
  /** The request that streams the draft's saves and locks, for a canvas open read-only. */
  draftEvents(): Request;
  /** The draft as the server holds it now. */
  currentDraft(): Promise<{ document: CanvasDocument; documentHash: string }>;
  /** A context layer's question through its saved draft's retrieval template, or two side by side. */
  tryRetrieval(body: { question: string; node?: string; compare?: string }): Promise<RetrievalTrials>;
}

function streamRequest(path: string, body: unknown): () => Request {
  return () => buildRequest(path, { method: 'POST', headers: { 'Content-Type': 'application/json', Accept: 'text/event-stream' }, body: JSON.stringify(body) });
}

export function designService(workspace: string, solution: string, design: string): DesignService {
  const path = { workspace, solution, design };
  const base = `/api/v1/workspaces/${encodeURIComponent(workspace)}/solutions/${encodeURIComponent(solution)}/designs/${encodeURIComponent(design)}`;
  return {
    run: (body) => streamRequest(`${base}/draft:run`, body),
    runNode: (node, body) => streamRequest(`${base}/draft/nodes/${encodeURIComponent(node)}:run`, body),
    resume: (runId, lastEventId) => buildRequest(`/api/v1/workspaces/${encodeURIComponent(workspace)}/runs/${encodeURIComponent(runId)}/events`, {
      headers: { Accept: 'text/event-stream', ...(lastEventId ? { 'Last-Event-ID': lastEventId } : {}) },
    }),
    decide: async (inboxId, decision) => {
      await api.POST('/api/v1/workspaces/{workspace}/inbox/{id}/decision', { params: { path: { workspace, id: inboxId } }, body: { decision } });
    },
    validate: async (draftHash) => asValidation((await api.POST('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:validate', {
      params: { path }, body: { baseHash: draftHash },
    })).data!),
    versions: async () => (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions', { params: { path, query: { limit: 100 } } })).data!.items.map(asVersion),
    version: async (number) => (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number}', {
      params: { path: { ...path, number } },
    })).data! as unknown as Version & { document: CanvasDocument },
    publish: async (body) => {
      const result = await api.POST('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}:publish', { params: { path }, body });
      return asPublicationOrPending(result.response.status, result.data!);
    },
    apps: async () => {
      const all = (await api.GET('/api/v1/workspaces/{workspace}/apps', { params: { path: { workspace }, query: { limit: 200 } } })).data!.items;
      return all.map((a) => ({ ...asApp(a), gated: (a.evaluationGates ?? []).length > 0 })).filter((a) => a.design.id === design || (a.design.slug === design && a.design.solution === solution));
    },
    workspace,
    sample: (file, onProgress) => upload<DraftSample>(`${base}/draft:sample`, file, onProgress),
    activate: async (version, reapply, confirm) => (await api.POST('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}:activate', {
      params: { path }, body: { version, ...(reapply ? { reapply } : {}), ...(confirm ? { confirm } : {}) },
    })).data!,
    draft: async (body) => (await api.POST('/api/v1/workspaces/{workspace}/prompts:draft', { params: { path: { workspace } }, body })).data!.text,
    diff: async (number, against) => (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number}/diff', {
      params: { path: { ...path, number }, query: { against: String(against) } },
    })).data!,
    history: async () => (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft/history', { params: { path, query: { limit: 50 } } })).data!.items,
    historySave: async (revision) => (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft/history/{revision}', {
      params: { path: { ...path, revision: Number(revision) } },
    })).data! as unknown as DraftSaveDocument,
    draftEvents: () => buildRequest(`${base}/draft/events`, { headers: { Accept: 'text/event-stream' } }),
    currentDraft: async () => {
      const current = (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft', { params: { path } })).data!;
      return { document: current.document as unknown as CanvasDocument, documentHash: current.documentHash };
    },
    tryRetrieval: async (body) => (await api.POST('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:try-retrieval', { params: { path }, body })).data!,
  };
}

/** The page's service and the draft's preparation (save what is unsaved, give the hash), for the panel's runs and the wide editor. */
export interface DesignContext {
  service: DesignService;
  prepare: () => Promise<string>;
}

export const DesignServiceContext = createContext<DesignContext | null>(null);

export function useDesignService(): DesignContext | null {
  return useContext(DesignServiceContext);
}
