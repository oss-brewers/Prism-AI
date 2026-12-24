import type { RJSFSchema } from '@rjsf/utils';
import { describe, expect, it } from 'vitest';

import { schemaValidator } from './schemaValidator';

const schema: RJSFSchema = {
  type: 'object',
  required: ['name', 'size'],
  additionalProperties: false,
  definitions: { positive: { type: 'integer', minimum: 1 } },
  properties: {
    name: { type: 'string', minLength: 2, maxLength: 5, pattern: '^[a-z]+$' },
    size: { $ref: '#/definitions/positive' },
    ratio: { type: 'number', exclusiveMinimum: 0, exclusiveMaximum: 1, maximum: 0.9 },
    mode: { type: 'string', enum: ['fast', 'careful'] },
    fixed: { const: 'yes' },
    contact: { type: 'string', format: 'email' },
    site: { type: 'string', format: 'uri' },
    key: { type: 'string', format: 'secret' },
    tags: { type: 'array', minItems: 1, maxItems: 2, items: { type: 'string' } },
    limit: { type: ['integer', 'null'] },
    nested: { type: 'object', properties: { depth: { type: 'integer', maximum: 3 } } },
    either: { anyOf: [{ type: 'string' }, { type: 'boolean' }] },
    exactly: { oneOf: [{ type: 'integer' }, { type: 'number', minimum: 10 }] },
    neither: { not: { type: 'string' } },
    both: { allOf: [{ type: 'integer' }, { minimum: 5 }] },
    never: false,
  },
};

function failuresOf(data: unknown): string[] {
  return schemaValidator
    .validateFormData(data, schema)
    .errors.map((error) => `${error.property ?? ''} ${error.name ?? ''}`);
}

describe('SchemaValidatorTests', () => {
  it('accepts data that meets the schema', () => {
    expect(
      failuresOf({
        name: 'box',
        size: 3,
        ratio: 0.5,
        mode: 'fast',
        fixed: 'yes',
        contact: 'priya@example.com',
        site: 'https://example.com',
        key: 'any text at all',
        tags: ['a'],
        limit: null,
        nested: { depth: 2 },
        either: true,
        exactly: 3,
        neither: 4,
        both: 6,
      }),
    ).toEqual([]);
    expect(schemaValidator.isValid(schema, { name: 'box', size: 1 }, schema)).toBe(true);
  });

  it('names each field that fails, and the rule it fails', () => {
    expect(
      failuresOf({
        name: 'B',
        ratio: 0.95,
        mode: 'slow',
        fixed: 'no',
        contact: 'not-an-address',
        site: 'not a url',
        tags: [],
        limit: 1.5,
        nested: { depth: 4 },
        either: 1,
        exactly: 12,
        neither: 'text',
        both: 2,
        never: 1,
        extra: true,
      }),
    ).toEqual([
      '.size required',
      '.name minLength',
      '.name pattern',
      '.ratio maximum',
      '.mode enum',
      '.fixed const',
      '.contact format',
      '.site format',
      '.tags minItems',
      '.limit type',
      '.nested.depth maximum',
      '.either anyOf',
      '.exactly oneOf',
      '.neither not',
      '.both minimum',
      '.never false schema',
      '.extra additionalProperties',
    ]);
  });

  it('checks the other bounds and the items of an array', () => {
    expect(failuresOf({ name: 'toolong', size: 0, ratio: 1, tags: ['a', 'b', 'c'] })).toEqual([
      '.name maxLength',
      '.size minimum',
      '.ratio maximum',
      '.ratio exclusiveMaximum',
      '.tags maxItems',
    ]);
    expect(failuresOf({ name: 'ab', size: 1, ratio: 0, tags: [1] })).toEqual([
      '.ratio exclusiveMinimum',
      '.tags.0 type',
    ]);
    expect(failuresOf('text')).toEqual([' type']);
  });

  it('treats an unknown reference as allowing anything, and runs custom validation', () => {
    const loose: RJSFSchema = { type: 'object', properties: { any: { $ref: '#/definitions/missing' } } };
    expect(schemaValidator.isValid(loose, { any: 1 }, loose)).toBe(true);

    const plain: RJSFSchema = { type: 'object', properties: { any: { type: 'integer' } } };
    const validated = schemaValidator.validateFormData({ any: 1 }, plain, (_, errors) => {
      errors.any?.addError('Custom says no.');
      return errors;
    });
    expect(validated.errors.map((error) => error.message)).toContain('Custom says no.');
    expect(schemaValidator.rawValidation(schema, {}).errors).toHaveLength(2);
  });
});
