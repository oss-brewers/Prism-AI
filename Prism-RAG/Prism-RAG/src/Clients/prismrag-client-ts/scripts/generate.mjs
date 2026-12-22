// Generates src/schema.d.ts from the committed OpenAPI description.
//
//   node scripts/generate.mjs           writes src/schema.d.ts
//   node scripts/generate.mjs --check   changes nothing and exits 1 when src/schema.d.ts is out of date
//   --description <path>                 reads another description, as the drift test does with a modified copy
//
// The check is what keeps the web client honest: a change to the API that is not reflected in the
// generated types fails the build instead of failing at run time.

import { existsSync } from 'node:fs';
import { readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const packageRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const descriptionArgument = process.argv.indexOf('--description');
const description =
  descriptionArgument > 0
    ? path.resolve(process.argv[descriptionArgument + 1])
    : path.resolve(packageRoot, '../../../openapi/v1.json');
const output = path.join(packageRoot, 'src', 'schema.d.ts');
const checkOnly = process.argv.includes('--check');

const normalise = (text) => text.replaceAll('\r\n', '\n').trimEnd();

if (!existsSync(description)) {
  console.error(`The API description ${description} does not exist.`);
  process.exit(1);
}

const { default: openapiTS, astToString } = await import('openapi-typescript');
const header = '// Generated from openapi/v1.json by "npm run generate". Do not edit.\n\n';
const generated = header + astToString(await openapiTS(pathToFileURL(description)));

if (!checkOnly) {
  await writeFile(output, generated, 'utf8');
  console.log('Wrote src/schema.d.ts from openapi/v1.json.');
  process.exit(0);
}

const current = existsSync(output) ? await readFile(output, 'utf8') : '';
if (normalise(current) !== normalise(generated)) {
  console.error('src/schema.d.ts does not match openapi/v1.json. Run "npm run generate --workspace @prismrag/client".');
  process.exit(1);
}
console.log('src/schema.d.ts matches openapi/v1.json.');
