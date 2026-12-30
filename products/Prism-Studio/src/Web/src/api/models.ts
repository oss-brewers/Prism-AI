// The Catalogue module's model answers (T8.1) as the client's types have them: the generated schema types a number as text or a number (the
// server reads either) and a missing value as null; the screens take numbers and leave a missing value out. An unknown price stays absent,
// never zero.
import type { components } from './schema.gen';
import type { ModelEntry, ModelSettings } from './pending';

type Schemas = components['schemas'];

export function asModelEntry(m: Schemas['ModelEntryView']): ModelEntry {
  return {
    id: m.id, name: m.name, connection: m.connection, kind: m.kind,
    ...(m.typicalCall ? { typicalCall: { cost: Number(m.typicalCall.cost), currency: m.typicalCall.currency } } : {}),
  };
}

export function asModelSettings(s: Schemas['ModelSettingsView']): ModelSettings {
  return {
    version: Number(s.version ?? 0),
    connections: (s.connections ?? []).map((c) => ({
      name: c.name, provider: c.provider, endpoint: c.endpoint, credentialSet: c.credentialSet,
      ...(c.allowInsecureTransport !== undefined ? { allowInsecureTransport: c.allowInsecureTransport } : {}),
    })),
    defaults: s.defaults ?? {},
    routes: (s.routes ?? []).map((r) => ({ name: r.name, models: r.models })),
    quotas: (s.quotas ?? []).map((q) => ({ name: q.name, limit: Number(q.limit), used: Number(q.used), unit: q.unit })),
  };
}
