import { anyType, outputValues } from './catalogue';
import type { CanvasVariables, LinkEdge, NodeType, StepNode } from './document';

/** A value a node may reference, as the variable picker offers it. */
export interface VariableOption {
  /** What goes between the braces: `sys.query`, `retrieval.content`. */
  readonly reference: string;
  readonly type: string;
  readonly group: 'system' | 'conversation' | 'environment' | 'container' | 'node';
  /** The node or container it comes from, for the label. */
  readonly source?: string;
  readonly description?: string | null;
}

/** The system variables every agent canvas has, with their types (design 04, section 4). */
export const systemVariables: readonly VariableOption[] = [
  { reference: 'sys.query', type: 'string', group: 'system' },
  { reference: 'sys.user_id', type: 'string', group: 'system' },
  { reference: 'sys.conversation_turns', type: 'number', group: 'system' },
  { reference: 'sys.files', type: 'array', group: 'system' },
  { reference: 'sys.history', type: 'array', group: 'system' },
];

/** True when a value of one type may fill a field of another, as the server checks a whole reference. */
export function accepts(fieldType: string | undefined, valueType: string): boolean {
  if (fieldType === undefined || valueType === anyType) {
    return true;
  }

  switch (fieldType) {
    case 'string':
      return valueType === 'string' || valueType === 'number' || valueType === 'boolean';
    case 'number':
    case 'integer':
      return valueType === 'number';
    case 'boolean':
    case 'object':
    case 'array':
      return valueType === fieldType;
    default:
      return false;
  }
}

/** The nodes upstream of a node in its own graph: those an edge path leads from. */
function upstream(nodeId: string, edges: readonly LinkEdge[]): Set<string> {
  const into = new Map<string, string[]>();
  for (const edge of edges) {
    into.set(edge.target, [...(into.get(edge.target) ?? []), edge.source]);
  }

  const seen = new Set<string>();
  const stack = [...(into.get(nodeId) ?? [])];
  for (let current = stack.pop(); current !== undefined; current = stack.pop()) {
    if (!seen.has(current)) {
      seen.add(current);
      stack.push(...(into.get(current) ?? []));
    }
  }

  return seen;
}

/**
 * What a node may reference (design 04, section 4): the system variables, the canvas's conversation and environment
 * variables, the variables of each container it is inside, and the outputs of the nodes upstream of it and of each
 * container that holds it. Nodes inside a body are not visible outside it.
 */
export function variablesFor(
  nodes: readonly StepNode[],
  edges: readonly LinkEdge[],
  catalogue: ReadonlyMap<string, NodeType>,
  variables: CanvasVariables | undefined,
  nodeId: string,
): VariableOption[] {
  const byId = new Map(nodes.map((node) => [node.id, node]));
  const options: VariableOption[] = [...systemVariables];
  for (const variable of variables?.conversation ?? []) {
    options.push({ reference: `conv.${variable.key}`, type: variable.type ?? 'string', group: 'conversation' });
  }

  for (const variable of variables?.environment ?? []) {
    options.push({ reference: `env.${variable.key}`, type: 'string', group: 'environment' });
  }

  const visible: string[] = [];
  let current = byId.get(nodeId);
  while (current) {
    for (const id of upstream(current.id, edges)) {
      visible.push(id);
    }

    const container = current.parentId === undefined ? undefined : byId.get(current.parentId);
    const type = container ? catalogue.get(container.data.nodeType) : undefined;
    if (container && type?.bodyScope) {
      for (const value of type.bodyValues) {
        options.push({
          reference: `${type.bodyScope}.${value.name}`,
          type: value.type,
          group: 'container',
          source: container.data.name ?? type.displayName,
          description: value.description,
        });
      }
    }

    current = container;
  }

  for (const id of visible) {
    const node = byId.get(id);
    if (!node) {
      continue;
    }

    const type = catalogue.get(node.data.nodeType);
    for (const value of outputValues(type, node.data.config)) {
      options.push({
        reference: `${id}.${value.name}`,
        type: value.type,
        group: 'node',
        source: node.data.name ?? type?.displayName ?? node.data.nodeType,
        description: value.description ?? null,
      });
    }
  }

  return options;
}

/** The options of a type a field accepts whose reference contains what was typed. */
export function filterVariables(
  options: readonly VariableOption[],
  query: string,
  fieldType?: string,
): VariableOption[] {
  const typed = query.trim().toLowerCase();
  return options.filter(
    (option) =>
      accepts(fieldType, option.type) && (typed.length === 0 || option.reference.toLowerCase().includes(typed)),
  );
}

/** The trigger before the caret that opens the picker: `{{` and what follows it, or `/` at the start of a word. */
export function triggerAt(text: string, caret: number): { start: number; query: string } | undefined {
  const before = text.slice(0, caret);
  const braces = /\{\{\s*([\w.]*)$/.exec(before);
  if (braces) {
    return { start: braces.index, query: braces[1] ?? '' };
  }

  const slash = /(^|\s)\/([\w.]*)$/.exec(before);
  if (slash) {
    return { start: slash.index + (slash[1]?.length ?? 0), query: slash[2] ?? '' };
  }

  return undefined;
}

/** Puts a well-formed reference in place of the trigger; answers the text and where the caret goes. */
export function insertReference(
  text: string,
  trigger: { start: number },
  caret: number,
  reference: string,
): { text: string; caret: number } {
  const inserted = `{{${reference}}}`;
  // A `}}` the person already typed after the caret closes the reference, and is not doubled.
  const after = text.slice(caret).replace(/^\s*\}\}/, '');
  return { text: text.slice(0, trigger.start) + inserted + after, caret: trigger.start + inserted.length };
}
