// Builds the package that is published to the npm registry, and packs it.
//
//   node scripts/pack.mjs --version 0.1.0 --out <folder>
//
// The workspace package exports its TypeScript sources, which the web client and Vitest read directly. The published
// package is the same code compiled to ES modules with declarations, in dist/, with a manifest of its own: the name,
// the version of the release, the dependencies, the repository the provenance statement names, and the access and
// provenance settings of `npm publish`. The tarball is written to the folder given (artifacts/packages/npm by default).

import { spawnSync } from 'node:child_process';
import { copyFile, mkdir, readFile, rm, writeFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const packageRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const solutionRoot = path.resolve(packageRoot, '../../..');
const argument = (name) => {
  const index = process.argv.indexOf(name);
  return index > 0 ? process.argv[index + 1] : undefined;
};

const manifest = JSON.parse(await readFile(path.join(packageRoot, 'package.json'), 'utf8'));
const version = (argument('--version') ?? process.env.PRISMRAG_VERSION ?? manifest.version).replace(/^v/, '');
const output = path.resolve(argument('--out') ?? path.join(solutionRoot, 'artifacts', 'packages', 'npm'));
const dist = path.join(packageRoot, 'dist');

await rm(dist, { recursive: true, force: true });
const tsc = createRequire(import.meta.url).resolve('typescript/bin/tsc');
const compiled = spawnSync(process.execPath, [tsc, '-p', path.join(packageRoot, 'tsconfig.build.json')], {
  stdio: 'inherit',
});
if (compiled.status !== 0) {
  process.exit(compiled.status ?? 1);
}

// The generated types are a declaration file, which the compiler does not copy.
await copyFile(path.join(packageRoot, 'src', 'schema.d.ts'), path.join(dist, 'schema.d.ts'));
await copyFile(path.join(packageRoot, 'README.md'), path.join(dist, 'README.md'));
await copyFile(path.resolve(solutionRoot, '..', 'LICENSE'), path.join(dist, 'LICENSE'));

const published = {
  name: manifest.name,
  version,
  description: manifest.description,
  license: manifest.license,
  type: 'module',
  main: './index.js',
  types: './index.d.ts',
  exports: { '.': { types: './index.d.ts', import: './index.js' } },
  sideEffects: false,
  engines: { node: '>=22' },
  dependencies: manifest.dependencies,
  repository: {
    type: 'git',
    url: 'git+https://github.com/oss-brewers/Prism-RAG.git',
    directory: 'Prism-RAG/src/Clients/prismrag-client-ts',
  },
  homepage: 'https://github.com/oss-brewers/Prism-RAG/tree/master/Prism-RAG/src/Clients/prismrag-client-ts#readme',
  keywords: ['prism-rag', 'rag', 'retrieval', 'openapi', 'client'],
  publishConfig: { access: 'public', provenance: true },
};
await writeFile(path.join(dist, 'package.json'), `${JSON.stringify(published, null, 2)}\n`, 'utf8');

await mkdir(output, { recursive: true });
const windows = process.platform === 'win32';
const packed = spawnSync(windows ? 'npm.cmd' : 'npm', ['pack', dist, '--pack-destination', output], {
  stdio: 'inherit',
  shell: windows,
});
process.exit(packed.status ?? 1);
