import {
  createErrorHandler,
  getDefaultFormState,
  toErrorSchema,
  unwrapErrorHandler,
  validationDataMerge,
  type CustomValidator,
  type ErrorTransformer,
  type RJSFSchema,
  type RJSFValidationError,
  type UiSchema,
  type ValidationData,
  type ValidatorType,
} from '@rjsf/utils';

/**
 * A validator of the JSON Schema the platform's forms use, for the JSON-Schema form library. It interprets the schema
 * rather than compiling it to code, because the web client's content security policy forbids evaluated code: the
 * library's own validator generates a function per schema, and provider schemas arrive at run time.
 *
 * It checks `type` (one or several), `required`, `properties`, `additionalProperties: false`, `items`, `enum`,
 * `const`, the number bounds, the string lengths, `pattern`, the formats `email` and `uri`, the item counts, `allOf`,
 * `anyOf`, `oneOf`, `not`, and `$ref` to `#/definitions/…` or `#/$defs/…`. Other keywords are not checked; the
 * server checks every value against the full schema again.
 */

type Schema = RJSFSchema;
type Definition = Schema | boolean;

interface Failure {
  /** The data's path, as `.a.b`; empty for the root. */
  readonly property: string;
  readonly name: string;
  readonly message: string;
  readonly params: Record<string, unknown>;
  readonly schemaPath: string;
}

const email = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

function typeOf(value: unknown): string {
  if (value === null) return 'null';
  if (Array.isArray(value)) return 'array';
  if (typeof value === 'number') return Number.isInteger(value) ? 'integer' : 'number';
  return typeof value;
}

function hasType(value: unknown, type: string): boolean {
  const actual = typeOf(value);
  return actual === type || (type === 'number' && actual === 'integer');
}

function same(left: unknown, right: unknown): boolean {
  return JSON.stringify(left) === JSON.stringify(right);
}

function resolve(definition: Definition, root: Schema): Definition {
  if (typeof definition === 'boolean' || typeof definition.$ref !== 'string') {
    return definition;
  }

  const match = /^#\/(definitions|\$defs)\/(.+)$/.exec(definition.$ref);
  const definitions = match
    ? (root[match[1] as 'definitions' | '$defs'] as Record<string, Definition> | undefined)
    : undefined;
  const target = match && definitions ? definitions[decodeURIComponent(match[2] ?? '')] : undefined;
  return target === undefined ? true : resolve(target, root);
}

function isUri(value: string): boolean {
  try {
    return new URL(value).protocol.length > 0;
  } catch {
    return false;
  }
}

/** Every failure of a value against a schema, depth first. */
function check(value: unknown, definition: Definition, root: Schema, property: string, schemaPath: string): Failure[] {
  // A value that is not given meets every schema; whether it must be given is its parent's `required`.
  if (value === undefined) {
    return [];
  }

  const schema = resolve(definition, root);
  if (schema === true) return [];
  if (schema === false)
    return [{ property, name: 'false schema', message: 'must not be given', params: {}, schemaPath }];

  const failures: Failure[] = [];
  const fail = (name: string, message: string, params: Record<string, unknown> = {}, at = property) => {
    failures.push({ property: at, name, message, params, schemaPath: `${schemaPath}/${name}` });
  };

  if (schema.type !== undefined) {
    const types = Array.isArray(schema.type) ? schema.type : [schema.type];
    if (!types.some((type) => hasType(value, type))) {
      fail('type', `must be ${types.join(' or ')}`, { type: types.join(',') });
      return failures;
    }
  }

  if (schema.enum !== undefined && !schema.enum.some((choice) => same(choice, value))) {
    fail('enum', 'must be one of the allowed values', { allowedValues: schema.enum });
  }

  if (schema.const !== undefined && !same(schema.const, value)) {
    fail('const', 'must be the allowed value', { allowedValue: schema.const });
  }

  if (typeof value === 'number') {
    if (typeof schema.minimum === 'number' && value < schema.minimum)
      fail('minimum', `must be >= ${String(schema.minimum)}`, { limit: schema.minimum });
    if (typeof schema.maximum === 'number' && value > schema.maximum)
      fail('maximum', `must be <= ${String(schema.maximum)}`, { limit: schema.maximum });
    if (typeof schema.exclusiveMinimum === 'number' && value <= schema.exclusiveMinimum)
      fail('exclusiveMinimum', `must be > ${String(schema.exclusiveMinimum)}`, { limit: schema.exclusiveMinimum });
    if (typeof schema.exclusiveMaximum === 'number' && value >= schema.exclusiveMaximum)
      fail('exclusiveMaximum', `must be < ${String(schema.exclusiveMaximum)}`, { limit: schema.exclusiveMaximum });
  }

  if (typeof value === 'string') {
    const length = Array.from(value).length;
    if (typeof schema.minLength === 'number' && length < schema.minLength)
      fail('minLength', `must have at least ${String(schema.minLength)} characters`, { limit: schema.minLength });
    if (typeof schema.maxLength === 'number' && length > schema.maxLength)
      fail('maxLength', `must have at most ${String(schema.maxLength)} characters`, { limit: schema.maxLength });
    if (typeof schema.pattern === 'string' && !new RegExp(schema.pattern, 'u').test(value))
      fail('pattern', `must match the pattern "${schema.pattern}"`, { pattern: schema.pattern });
    if (schema.format === 'email' && !email.test(value))
      fail('format', 'must be an email address', { format: 'email' });
    if (schema.format === 'uri' && !isUri(value))
      fail('format', 'must be an address such as https://example.com', { format: 'uri' });
  }

  if (Array.isArray(value)) {
    if (typeof schema.minItems === 'number' && value.length < schema.minItems)
      fail('minItems', `must have at least ${String(schema.minItems)} items`, { limit: schema.minItems });
    if (typeof schema.maxItems === 'number' && value.length > schema.maxItems)
      fail('maxItems', `must have at most ${String(schema.maxItems)} items`, { limit: schema.maxItems });
    if (schema.items !== undefined && !Array.isArray(schema.items)) {
      const items = schema.items;
      value.forEach((item, index) =>
        failures.push(...check(item, items, root, `${property}.${String(index)}`, `${schemaPath}/items`)),
      );
    }
  }

  if (typeOf(value) === 'object') {
    const object = value as Record<string, unknown>;
    for (const name of schema.required ?? []) {
      if (object[name] === undefined) {
        fail('required', `must have required property '${name}'`, { missingProperty: name }, `${property}.${name}`);
      }
    }

    const properties = schema.properties ?? {};
    for (const [name, inner] of Object.entries(properties)) {
      failures.push(...check(object[name], inner, root, `${property}.${name}`, `${schemaPath}/properties/${name}`));
    }

    if (schema.additionalProperties === false) {
      for (const name of Object.keys(object).filter((key) => !(key in properties) && object[key] !== undefined)) {
        fail(
          'additionalProperties',
          'must not have other properties',
          { additionalProperty: name },
          `${property}.${name}`,
        );
      }
    }
  }

  (schema.allOf ?? []).forEach((inner, index) =>
    failures.push(...check(value, inner, root, property, `${schemaPath}/allOf/${String(index)}`)),
  );
  if (schema.anyOf && !schema.anyOf.some((inner) => check(value, inner, root, property, schemaPath).length === 0)) {
    fail('anyOf', 'must match a schema in anyOf');
  }

  if (
    schema.oneOf &&
    schema.oneOf.filter((inner) => check(value, inner, root, property, schemaPath).length === 0).length !== 1
  ) {
    fail('oneOf', 'must match exactly one schema in oneOf');
  }

  if (schema.not !== undefined && check(value, schema.not, root, property, schemaPath).length === 0) {
    fail('not', 'must not match the schema in not');
  }

  return failures;
}

function toValidationErrors(failures: readonly Failure[]): RJSFValidationError[] {
  return failures.map((failure) => ({
    name: failure.name,
    property: failure.property,
    message: failure.message,
    params: failure.params,
    stack: `${failure.property} ${failure.message}`.trim(),
    schemaPath: failure.schemaPath,
  }));
}

// The failures as they are: the library only shows them in its playground, whose type for them is the caller's.
const rawValidation: ValidatorType['rawValidation'] = (schema, formData) => ({
  errors: check(formData, schema, schema, '', '#') as never[],
});

/** The validator the schema forms use. */
export const schemaValidator: ValidatorType = {
  validateFormData(
    formData: unknown,
    schema: Schema,
    customValidate?: CustomValidator,
    transformErrors?: ErrorTransformer,
    uiSchema?: UiSchema,
  ): ValidationData<unknown> {
    let errors = toValidationErrors(check(formData, schema, schema, '', '#'));
    if (transformErrors) {
      errors = transformErrors(errors, uiSchema);
    }

    const errorSchema = toErrorSchema(errors);
    if (!customValidate) {
      return { errors, errorSchema };
    }

    const filled: unknown = getDefaultFormState(schemaValidator, schema, formData, schema, true);
    const handler = customValidate(filled, createErrorHandler(filled), uiSchema, errorSchema);
    return validationDataMerge({ errors, errorSchema }, unwrapErrorHandler(handler));
  },

  isValid(schema: Schema, formData: unknown, rootSchema: Schema): boolean {
    return check(formData, schema, rootSchema, '', '#').length === 0;
  },

  rawValidation,
};
