import { beginType, defaultInput, errorPort, type CanvasKind, type NodeType } from './document';

/** A port of a node: where an edge leaves or enters, with the kind of value that flows through it. */
export interface Port {
  readonly name: string;
  readonly dataType: string;
  readonly allowsMultiple: boolean;
}

/** A value a node writes when it finishes, which later nodes reference as `{{nodeId.name}}`. */
export interface NodeValue {
  readonly name: string;
  readonly type: string;
  readonly description?: string | null;
}

/** The kind of value that matches every other. */
export const anyType = 'any';

/** The pipeline node types of which a pipeline has one (FR-ING-020): Parser, a chunker, Indexer. */
export const pipelineTypes = {
  parser: 'parser',
  chunkers: new Set(['chunker.token', 'chunker.title']),
  indexer: 'indexer',
} as const;

/** The catalogue by type id. */
export function catalogueOf(types: readonly NodeType[]): ReadonlyMap<string, NodeType> {
  return new Map(types.map((type) => [type.typeId, type]));
}

/** Whether nodes of a type hold a body of nodes: Loop, Iteration and Parallel. */
export function isContainer(type: NodeType | undefined): boolean {
  return type?.uiHints.container === 'true';
}

function objectOf(value: unknown): Record<string, unknown> | undefined {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
    ? (value as Record<string, unknown>)
    : undefined;
}

/** Whether a node's error policy sends a failure out of its `error` port. */
export function branchesOnError(config: Readonly<Record<string, unknown>>): boolean {
  return objectOf(config.onError)?.action === 'branch';
}

/**
 * A node's output ports: those its type declares, one per item of the configuration property that names further
 * ports (the cases of a Switch, the categories of a Categorize node), and `error` when its policy branches.
 */
export function outputPorts(type: NodeType | undefined, config: Readonly<Record<string, unknown>>): Port[] {
  const ports: Port[] = (type?.outputs ?? [{ name: 'default', dataType: anyType }]).map((port) => ({
    name: port.name,
    dataType: port.dataType,
    allowsMultiple: true,
  }));
  const configured = type?.configuredOutputs ? config[type.configuredOutputs] : undefined;
  const dataType = ports[0]?.dataType ?? anyType;
  if (Array.isArray(configured)) {
    for (const item of configured) {
      const name = objectOf(item)?.name;
      if (typeof name === 'string' && name.length > 0 && !ports.some((port) => port.name === name)) {
        ports.push({ name, dataType, allowsMultiple: true });
      }
    }
  }

  if (branchesOnError(config) && !ports.some((port) => port.name === errorPort)) {
    ports.push({ name: errorPort, dataType, allowsMultiple: true });
  }

  return ports;
}

/** A node's input: the one its type declares, or one that takes any value and any number of edges. */
export function inputPort(type: NodeType | undefined): Port {
  const declared = type?.inputs?.[0];
  return declared
    ? { name: declared.name, dataType: declared.dataType, allowsMultiple: declared.allowsMultiple ?? false }
    : { name: defaultInput, dataType: anyType, allowsMultiple: true };
}

/** Whether a node of a type has an input at all: Begin starts the canvas, so nothing enters it. */
export function hasInput(typeId: string): boolean {
  return typeId !== beginType;
}

/** Whether a value of one kind may flow into a port of another. */
export function compatible(from: string, to: string): boolean {
  return from === anyType || to === anyType || from === to;
}

/** The values a node writes: those its type declares and those its configuration declares (a Code node's outputs). */
export function outputValues(type: NodeType | undefined, config: Readonly<Record<string, unknown>>): NodeValue[] {
  const values: NodeValue[] = (type?.outputValues ?? []).map((value) => ({ ...value }));
  const configured = type?.configuredValues ? config[type.configuredValues] : undefined;
  if (Array.isArray(configured)) {
    for (const item of configured) {
      const entry = objectOf(item);
      if (typeof entry?.name === 'string' && !values.some((value) => value.name === entry.name)) {
        values.push({ name: entry.name, type: typeof entry.type === 'string' ? entry.type : anyType });
      }
    }
  }

  return values;
}

/** The defaults of a configuration: each top-level property's `default`, as the type's schema gives it. */
export function defaultConfig(type: NodeType | undefined): Record<string, unknown> {
  const schema = objectOf(type?.configSchema);
  const properties = objectOf(schema?.properties) ?? {};
  const config: Record<string, unknown> = {};
  for (const [name, property] of Object.entries(properties)) {
    const fallback = objectOf(property)?.default;
    if (fallback !== undefined) {
      config[name] = structuredClone(fallback);
    }
  }

  return config;
}

/**
 * The single-use node types already on a canvas, which the palette no longer offers: Begin, and in a pipeline the
 * Parser, the chunker and the Indexer (FR-ING-020).
 */
export function exhaustedTypes(kind: CanvasKind, present: Iterable<string>): (typeId: string) => boolean {
  const types = new Set(present);
  const hasChunker = [...types].some((typeId) => pipelineTypes.chunkers.has(typeId));
  return (typeId) => {
    if (typeId === beginType) {
      return types.has(beginType);
    }

    if (kind !== 'pipeline') {
      return false;
    }

    if (pipelineTypes.chunkers.has(typeId)) {
      return hasChunker;
    }

    return (typeId === pipelineTypes.parser || typeId === pipelineTypes.indexer) && types.has(typeId);
  };
}
