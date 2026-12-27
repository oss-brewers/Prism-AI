// The catalogue drives the canvas (L10, section 6.4): ports, inputs, values, defaults and layout hints come from each type's descriptor. This
// file holds no list of node types; WebKnowsNoNodeKind.test.ts fails on a type's identifier in the source, apart from `begin` and `agent`.
import type { NodeDescriptor } from '@/api/pending';
import type { components } from '@/api/schema.gen';
import { defaultPort, errorPort, type CanvasKind, type CanvasNodeDocument } from './document';

export type Catalogue = ReadonlyMap<string, NodeDescriptor>;

/** The node types as the server's catalogue route answers them (T5.3): the same fields, each configuration schema as an object, nulls left out. */
export function fromServer(nodes: readonly components['schemas']['CatalogueNodeView'][]): NodeDescriptor[] {
  return nodes.map(({ configSchema, configuredOutputs, disabledReason, configuredValues: _cv, bodyScope: _bs, bodyValues: _bv, ...rest }) => ({
    ...rest,
    configSchema: (configSchema ?? {}) as Record<string, unknown>,
    inputs: (rest.inputs ?? []).map((p) => ({ name: p.name, dataType: p.dataType })),
    outputs: (rest.outputs ?? []).map((p) => ({ name: p.name, dataType: p.dataType })),
    outputValues: (rest.outputValues ?? []).map((v) => ({ name: v.name, type: v.type })),
    ...(configuredOutputs ? { configuredOutputs } : {}),
    ...(disabledReason ? { disabledReason } : {}),
  }));
}

export function indexCatalogue(nodes: readonly NodeDescriptor[]): Catalogue {
  return new Map(nodes.map((n) => [n.typeId, n]));
}

export type VisualType = 'step' | 'container' | 'hub' | 'attachment' | 'member';

export function visualType(descriptor: NodeDescriptor | undefined): VisualType {
  const role = descriptor?.role;
  return role === 'container' || role === 'hub' || role === 'attachment' || role === 'member' ? role : 'step';
}

export function hint(descriptor: NodeDescriptor | undefined, name: string): string | undefined {
  return descriptor?.uiHints?.[name];
}

function pointerGet(value: unknown, pointer: string): unknown {
  return pointer.split('/').filter(Boolean).reduce<unknown>((v, part) => (v !== null && typeof v === 'object' ? (v as Record<string, unknown>)[part.replace(/~1/g, '/').replace(/~0/g, '~')] : undefined), value);
}

/** The ports a node has: the type's outputs, one for each item of its configured outputs, and `error` when its error policy branches. */
export function outputPorts(descriptor: NodeDescriptor | undefined, config: Record<string, unknown> | undefined): string[] {
  if (!descriptor) return [];
  const ports = descriptor.outputs.map((o) => o.name);
  if (descriptor.configuredOutputs) {
    const items = pointerGet(config ?? {}, descriptor.configuredOutputs);
    if (Array.isArray(items)) {
      items.forEach((item, i) => {
        const record = item !== null && typeof item === 'object' ? (item as { port?: unknown; name?: unknown }) : {};
        const name = typeof record.port === 'string' ? record.port : typeof record.name === 'string' ? record.name : `case-${i + 1}`;
        if (!ports.includes(name)) ports.unshift(name);
      });
    }
  }
  const onError = (config?.onError ?? null) as { action?: string } | null;
  if (onError?.action === 'branch' && !ports.includes(errorPort)) ports.push(errorPort);
  return ports;
}

/** Whether a port of the type is one an edge may leave by: the type's outputs, or `default` for a type with a single unnamed output. */
export function hasPort(descriptor: NodeDescriptor | undefined, config: Record<string, unknown> | undefined, port: string): boolean {
  const ports = outputPorts(descriptor, config);
  return ports.includes(port) || (port === defaultPort && ports.length === 1 && ports[0] === defaultPort);
}

export function hasInput(descriptor: NodeDescriptor | undefined): boolean {
  return (descriptor?.inputs.length ?? 0) > 0;
}

export function outputValues(descriptor: NodeDescriptor | undefined): { name: string; type: string }[] {
  return descriptor?.outputValues ?? [];
}

/** A new node's configuration: its schema's defaults. */
export function defaultConfig(descriptor: NodeDescriptor | undefined): Record<string, unknown> {
  const properties = (descriptor?.configSchema as { properties?: Record<string, { default?: unknown; type?: string; properties?: unknown }> } | undefined)?.properties ?? {};
  const config: Record<string, unknown> = {};
  for (const [name, schema] of Object.entries(properties)) {
    if (schema.default !== undefined) config[name] = schema.default;
  }
  return config;
}

/** Types of the kind that may not be placed again (not repeatable and present). */
export function exhaustedTypes(catalogue: Catalogue, present: readonly CanvasNodeDocument[]): Set<string> {
  const placed = new Set(present.map((n) => n.type));
  return new Set([...catalogue.values()].filter((d) => !d.repeatable && placed.has(d.typeId)).map((d) => d.typeId));
}

/** The hub of an agent canvas: the one node of the hub's role. */
export function hubOf(catalogue: Catalogue, nodes: readonly CanvasNodeDocument[]): CanvasNodeDocument | undefined {
  return nodes.find((n) => visualType(catalogue.get(n.type)) === 'hub');
}

/** For an attachment, the hub's port it attaches to. */
export function attachmentPort(descriptor: NodeDescriptor | undefined): string | undefined {
  return visualType(descriptor) === 'attachment' ? hint(descriptor, 'port') : undefined;
}

export function forKind(nodes: readonly NodeDescriptor[], kind: CanvasKind): NodeDescriptor[] {
  return nodes.filter((n) => n.kinds.includes(kind));
}
