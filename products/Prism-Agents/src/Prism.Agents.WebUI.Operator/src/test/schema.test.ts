import { describe, expect, it } from 'vitest';
import { answerFormOf, checkAgainstSchema } from '../schema';

describe("checking an answer against the question's schema", () => {
  const order = { type: 'object', properties: { order: { type: 'string', pattern: '^\\d+$' }, quantity: { type: 'integer', minimum: 1 } }, required: ['order'], additionalProperties: false };

  it('accepts an answer that matches', () => {
    expect(checkAgainstSchema(order, { order: '42', quantity: 2 })).toEqual([]);
  });

  it('names each fault of one that does not', () => {
    expect(checkAgainstSchema(order, { quantity: 0, colour: 'red' })).toEqual(["'order' is required.", "'quantity' must be at least 1.", "'colour' is not allowed."]);
    expect(checkAgainstSchema(order, { order: 'x42' })).toEqual(["'order' must match the pattern ^\\d+$."]);
    expect(checkAgainstSchema(order, 'forty-two')).toEqual(['The answer must be an object.']);
  });

  it('checks enumerations, lengths, items and alternatives', () => {
    expect(checkAgainstSchema({ enum: ['yes', 'no'] }, 'maybe')).toHaveLength(1);
    expect(checkAgainstSchema({ type: 'string', minLength: 3 }, 'ab')).toEqual(['The answer must have at least 3 characters.']);
    expect(checkAgainstSchema({ type: 'array', items: { type: 'number' }, maxItems: 2 }, [1, 'x', 3])).toEqual(['The answer must have at most 2 items.', "'[1]' must be a number."]);
    expect(checkAgainstSchema({ anyOf: [{ type: 'string' }, { type: 'number' }] }, true)).toHaveLength(1);
    expect(checkAgainstSchema({ type: ['string', 'null'] }, null)).toEqual([]);
    expect(checkAgainstSchema(undefined, { anything: 1 })).toEqual([]);
  });

  it('chooses the form an answer is best written in', () => {
    expect(answerFormOf(undefined)).toEqual({ kind: 'text', schema: undefined });
    expect(answerFormOf({ type: 'string' }).kind).toBe('text');
    expect(answerFormOf({ enum: ['a', 'b'] })).toEqual({ kind: 'choice', options: ['a', 'b'] });
    expect(answerFormOf({ type: 'integer' })).toEqual({ kind: 'number', integer: true });
    expect(answerFormOf({ type: 'boolean' }).kind).toBe('boolean');
    expect(answerFormOf(order).kind).toBe('json');
  });
});
