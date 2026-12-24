import type { Json } from './api/types';

// A check of an answer against the JSON schema a question gave (ask_user's answer_schema), before it is sent, so that the operator sees what
// is wrong as they type. It covers the keywords a question's schema uses; the server checks the answer again with its own checker
// (JsonSchemaChecker), and its refusal, tool.arguments_invalid, is shown as it comes.

type Schema = { [keyword: string]: Json };

const isObject = (value: unknown): value is { [key: string]: Json } => typeof value === 'object' && value !== null && !Array.isArray(value);

function typeOf(value: Json): string {
  if (value === null) return 'null';
  if (Array.isArray(value)) return 'array';
  if (typeof value === 'number') return Number.isInteger(value) ? 'integer' : 'number';
  return typeof value;
}

function matchesType(value: Json, type: string): boolean {
  const actual = typeOf(value);
  return actual === type || (type === 'number' && actual === 'integer');
}

function equal(a: Json, b: Json): boolean {
  return JSON.stringify(a) === JSON.stringify(b);
}

const where = (path: string) => (path === '' ? 'The answer' : `'${path}'`);

/** The faults of a value against a schema; none when it matches. A schema that is not an object accepts anything. */
export function checkAgainstSchema(schema: Json | undefined, value: Json, path = ''): string[] {
  if (!isObject(schema)) return [];
  const s = schema as Schema;
  const faults: string[] = [];

  const type = s['type'];
  if (typeof type === 'string' && !matchesType(value, type)) return [`${where(path)} must be ${article(type)}.`];
  if (Array.isArray(type) && !type.some((t) => typeof t === 'string' && matchesType(value, t))) {
    return [`${where(path)} must be one of: ${type.join(', ')}.`];
  }
  if (Array.isArray(s['enum']) && !s['enum'].some((option) => equal(option, value))) {
    faults.push(`${where(path)} must be one of ${s['enum'].map((o) => JSON.stringify(o)).join(', ')}.`);
  }
  if ('const' in s && !equal(s['const'] as Json, value)) faults.push(`${where(path)} must be ${JSON.stringify(s['const'])}.`);

  if (typeof value === 'string') {
    if (typeof s['minLength'] === 'number' && [...value].length < s['minLength']) faults.push(`${where(path)} must have at least ${s['minLength']} characters.`);
    if (typeof s['maxLength'] === 'number' && [...value].length > s['maxLength']) faults.push(`${where(path)} must have at most ${s['maxLength']} characters.`);
    if (typeof s['pattern'] === 'string') {
      try {
        if (!new RegExp(s['pattern'], 'u').test(value)) faults.push(`${where(path)} must match the pattern ${s['pattern']}.`);
      } catch {
        // a pattern the browser cannot read: the server decides
      }
    }
  }

  if (typeof value === 'number') {
    if (typeof s['minimum'] === 'number' && value < s['minimum']) faults.push(`${where(path)} must be at least ${s['minimum']}.`);
    if (typeof s['maximum'] === 'number' && value > s['maximum']) faults.push(`${where(path)} must be at most ${s['maximum']}.`);
    if (typeof s['exclusiveMinimum'] === 'number' && value <= s['exclusiveMinimum']) faults.push(`${where(path)} must be more than ${s['exclusiveMinimum']}.`);
    if (typeof s['exclusiveMaximum'] === 'number' && value >= s['exclusiveMaximum']) faults.push(`${where(path)} must be less than ${s['exclusiveMaximum']}.`);
  }

  if (Array.isArray(value)) {
    if (typeof s['minItems'] === 'number' && value.length < s['minItems']) faults.push(`${where(path)} must have at least ${s['minItems']} items.`);
    if (typeof s['maxItems'] === 'number' && value.length > s['maxItems']) faults.push(`${where(path)} must have at most ${s['maxItems']} items.`);
    if (isObject(s['items'])) value.forEach((item, i) => faults.push(...checkAgainstSchema(s['items'], item, `${path}[${i}]`)));
  }

  if (isObject(value)) {
    const properties = isObject(s['properties']) ? s['properties'] : {};
    if (Array.isArray(s['required'])) {
      for (const name of s['required']) {
        if (typeof name === 'string' && !(name in value)) faults.push(`${where(join(path, name))} is required.`);
      }
    }
    for (const [name, item] of Object.entries(value)) {
      if (name in properties) faults.push(...checkAgainstSchema(properties[name], item, join(path, name)));
      else if (s['additionalProperties'] === false) faults.push(`${where(join(path, name))} is not allowed.`);
      else if (isObject(s['additionalProperties'])) faults.push(...checkAgainstSchema(s['additionalProperties'], item, join(path, name)));
    }
  }

  for (const part of Array.isArray(s['allOf']) ? s['allOf'] : []) faults.push(...checkAgainstSchema(part, value, path));
  if (Array.isArray(s['anyOf']) && !s['anyOf'].some((part) => checkAgainstSchema(part, value, path).length === 0)) {
    faults.push(`${where(path)} matches none of the allowed forms.`);
  }
  if (Array.isArray(s['oneOf']) && s['oneOf'].filter((part) => checkAgainstSchema(part, value, path).length === 0).length !== 1) {
    faults.push(`${where(path)} must match exactly one of the allowed forms.`);
  }
  return faults;
}

function join(path: string, name: string): string {
  return path === '' ? name : `${path}.${name}`;
}

function article(type: string): string {
  return /^[aeiou]/.test(type) ? `an ${type}` : `a ${type}`;
}

/** How an answer to a question is best written: free text, a choice, a number, yes or no, or JSON. */
export type AnswerForm =
  | { kind: 'text'; schema: Json | undefined }
  | { kind: 'choice'; options: Json[] }
  | { kind: 'number'; integer: boolean }
  | { kind: 'boolean' }
  | { kind: 'json' };

export function answerFormOf(schema: Json | undefined): AnswerForm {
  if (!isObject(schema)) return { kind: 'text', schema: undefined };
  if (Array.isArray(schema['enum']) && schema['enum'].length > 0) return { kind: 'choice', options: schema['enum'] };
  switch (schema['type']) {
    case 'string':
      return { kind: 'text', schema };
    case 'number':
    case 'integer':
      return { kind: 'number', integer: schema['type'] === 'integer' };
    case 'boolean':
      return { kind: 'boolean' };
    default:
      return { kind: 'json' };
  }
}
