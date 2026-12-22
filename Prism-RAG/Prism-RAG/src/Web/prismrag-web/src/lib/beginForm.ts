import type { FormSchema } from '@/components/SchemaForm';

type Json = Record<string, unknown>;

/** A field of Begin's form, as its configuration declares it. */
export interface BeginInput {
  readonly name: string;
  readonly label?: string;
  readonly type: string;
  readonly required?: boolean;
  readonly options?: readonly string[];
}

/** The fields of Begin's form, from a configuration that holds them as `inputs`. */
export function inputsOf(config: Json | undefined | null): BeginInput[] {
  const inputs = config?.inputs;
  return Array.isArray(inputs)
    ? inputs.flatMap((input: unknown) => {
        const field = typeof input === 'object' && input !== null ? (input as Json) : {};
        return typeof field.name === 'string' && typeof field.type === 'string'
          ? [
              {
                name: field.name,
                type: field.type,
                ...(typeof field.label === 'string' ? { label: field.label } : {}),
                ...(field.required === true ? { required: true } : {}),
                ...(Array.isArray(field.options)
                  ? { options: field.options.filter((option): option is string => typeof option === 'string') }
                  : {}),
              },
            ]
          : [];
      })
    : [];
}

/** Begin's form as a schema the form component renders: a file field is left out, as a test run takes no files here. */
export function beginFormSchema(inputs: readonly BeginInput[]): FormSchema {
  const properties: Record<string, Json> = {};
  for (const input of inputs) {
    const title = input.label ?? input.name;
    switch (input.type) {
      case 'number':
        properties[input.name] = { type: 'number', title };
        break;
      case 'boolean':
        properties[input.name] = { type: 'boolean', title };
        break;
      case 'dropdown':
        properties[input.name] = { type: 'string', title, enum: input.options ?? [] };
        break;
      case 'file':
        break;
      default:
        properties[input.name] = { type: 'string', title };
    }
  }

  const schema: FormSchema = {
    type: 'object',
    properties,
    required: inputs.filter((input) => input.required && input.name in properties).map((input) => input.name),
  };
  return schema;
}
