// What the contract tests read: the committed description, design 08's route tables, the plan's status, and the client's own sources.
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, resolve } from 'node:path';

export const web = resolve(__dirname, '../..');
export const repository = resolve(web, '../../../..');

const methods = ['get', 'put', 'post', 'patch', 'delete'] as const;

/** Parameters written as {}: the names differ between documents, the shapes do not. */
export function shape(path: string): string {
  return path.replace(/\{\*\*[^}]+\}/g, '*').replace(/\{[^}]+\}/g, '{}');
}

/** Every "METHOD /path" openapi/v1.json describes. */
export function described(): Set<string> {
  const document = JSON.parse(readFileSync(join(web, '../../openapi/v1.json'), 'utf8')) as { paths: Record<string, Record<string, unknown>> };
  const pairs = new Set<string>();
  for (const [path, item] of Object.entries(document.paths)) {
    for (const method of methods) if (item[method] !== undefined) pairs.add(`${method.toUpperCase()} ${shape(path)}`);
  }
  return pairs;
}

export function describedPaths(): Set<string> {
  return new Set([...described()].map((pair) => pair.slice(pair.indexOf(' ') + 1)));
}

/** The context component's own paths (its OpenAPI description), which Studio forwards under /context/{binding} (L06, section 7.2). */
export function contextDescribedPaths(): Set<string> {
  const description = JSON.parse(readFileSync(join(repository, 'products/Prism-RAG/Prism-RAG/openapi/v1.json'), 'utf8')) as { paths: Record<string, unknown> };
  return new Set(Object.keys(description.paths).map(shape));
}

/** The route patterns of design 08, section 2: every code span of its route tables, split into its paths, with the workspace prefix left out. */
export function designRoutes(): string[] {
  const text = readFileSync(join(repository, 'design/Prism-Studio/design/08-api-and-web-client.md'), 'utf8');
  const section = text.slice(text.indexOf('## 2. Routes'), text.indexOf('## 3. The web client'));
  const patterns: string[] = [];
  for (const row of section.split('\n').filter((l) => l.startsWith('| `'))) {
    const cell = row.split('|')[1] ?? '';
    for (const span of cell.match(/`[^`]+`/g) ?? []) {
      for (const token of span.slice(1, -1).split(/[\s,]+/)) {
        const cleaned = token.replace(/^…/, '').replace(/\?.*$/, '');
        if (cleaned.startsWith('/') || cleaned.startsWith(':')) patterns.push(shape(cleaned));
      }
    }
  }
  return patterns;
}

const workspacePrefix = '/api/v1/workspaces/{}';

/** A client path in design 08's form: without /api/v1, and without the workspace prefix where it has one. */
export function inDesignForm(path: string): string {
  const p = shape(path);
  if (p === workspacePrefix) return '/workspaces/{}';
  if (p.startsWith(`${workspacePrefix}/`)) return p.slice(workspacePrefix.length);
  if (p.startsWith(`${workspacePrefix}:`)) return p.slice(workspacePrefix.length);
  return p.replace(/^\/api\/v1/, '');
}

/**
 * Whether design 08 lists a path. Its tables are terse: `…/draft:validate` stands for the path that ends so, `:unlock` for the action beside
 * the one before it, `/members` for the collection and its items, `/models/*` for everything below.
 */
export function designLists(path: string, patterns: string[] = designRoutes()): boolean {
  const p = inDesignForm(path);
  return patterns.some((pattern) => {
    if (pattern.endsWith('*')) {
      const base = pattern.replace(/\/?\*$/, '');
      return p === base || p.startsWith(`${base}/`);
    }
    return p === pattern || p.endsWith(pattern) || p.endsWith(`${pattern}/{}`);
  });
}

/** The work packages STATUS.md marks done. */
export function donePackages(): Set<string> {
  const text = readFileSync(join(repository, 'design/Prism-Studio/implementation/STATUS.md'), 'utf8');
  const done = new Set<string>();
  for (const m of text.matchAll(/^\| (T\d+\.\d+) \| [^|]* \| \w \| [^|]* \| Done \|/gm)) done.add(m[1]!);
  return done;
}

function files(directory: string): string[] {
  return readdirSync(directory).flatMap((name) => {
    const full = join(directory, name);
    return statSync(full).isDirectory() ? files(full) : [full];
  });
}

/** Every path the client's own code names: a string or template literal that starts with /api/ or /.well-known/. */
export function requestedPaths(): { file: string; path: string }[] {
  const sources = files(join(web, 'src')).filter((f) => /\.(ts|tsx)$/.test(f) && !/\.test\.tsx?$/.test(f)
    && !/[\\/](mocks|test)[\\/]/.test(f) && !f.endsWith('.gen.ts') && !f.endsWith('pending.ts'));
  const found: { file: string; path: string }[] = [];
  for (const file of sources) {
    const text = readFileSync(file, 'utf8');
    for (const m of text.matchAll(/(['"`])(\/(?:api|rag|\.well-known)\/[^'"`\s]*)\1/g)) {
      found.push({ file, path: m[2]!.replace(/\$\{[^}]+\}/g, '{}').replace(/\?.*$/, '') });
    }
  }
  return found;
}
