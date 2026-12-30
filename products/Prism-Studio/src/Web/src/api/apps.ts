// The Apps module's answers (T9.3) as the client's types have them: the generated schema types a number as text or a number (the server reads
// either), and a missing value as null; the screens take numbers and leave a missing value out.
import type { components } from './schema.gen';
import type { App, DesignKind, Person } from './pending';

type Schemas = components['schemas'];

/** A field of the form an app's live version declares on its Start node: a value of a run's `input.fields`, by its name. */
export interface AppInputField {
  name: string;
  /** A type the client does not know is taken as text, as the server takes a type that is not said. */
  type: 'text' | 'paragraph' | 'dropdown' | 'number' | 'boolean' | 'file' | 'json';
  required: boolean;
  label?: string;
  description?: string;
  /** The choices of a dropdown. */
  options: string[];
}

/** The input an app's live version takes (design 04, section 5.3), for the form that starts a run. */
export interface AppInput {
  /** The version the form is of: the live one. */
  version: number;
  mode: 'conversational' | 'task' | 'webhook';
  fields: AppInputField[];
}

const inputTypes: readonly AppInputField['type'][] = ['text', 'paragraph', 'dropdown', 'number', 'boolean', 'file', 'json'];

function asAppInput(i: Schemas['AppInputView']): AppInput {
  return {
    version: Number(i.version), mode: i.mode === 'task' || i.mode === 'webhook' ? i.mode : 'conversational',
    fields: i.fields.map((f) => ({
      name: f.name, type: inputTypes.find((known) => known === f.type) ?? 'text', required: f.required, options: f.options ?? [],
      ...(f.label ? { label: f.label } : {}), ...(f.description ? { description: f.description } : {}),
    })),
  };
}

/** An app with its live version, its design's latest version and whether they differ; the single read of an app also carries the form its
 *  live version declares (`input`), which the list, a change of the app and a change of its live version do not. */
export function asApp(a: Schemas['AppInfoView']): App & { latestVersion?: number; differs: boolean; access: string; input?: AppInput } {
  return {
    id: a.id, slug: a.slug, name: a.name, kind: a.kind as App['kind'], enabled: a.enabled, updatedAt: a.updatedAt, etag: a.etag, differs: a.differs, access: a.access,
    design: { id: a.design.id, slug: a.design.slug, kind: a.design.kind as DesignKind, solution: a.design.solution },
    ...(a.liveVersion !== null && a.liveVersion !== undefined ? { liveVersion: Number(a.liveVersion) } : {}),
    ...(a.latestVersion !== null && a.latestVersion !== undefined ? { latestVersion: Number(a.latestVersion) } : {}),
    ...(a.input && a.input.fields.length > 0 ? { input: asAppInput(a.input) } : {}),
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
