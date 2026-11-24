import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { gzipSync } from 'node:zlib';

import react from '@vitejs/plugin-react';
import { defineConfig, type Plugin } from 'vite';

const projectRoot = path.dirname(fileURLToPath(import.meta.url));

/** Paths the browser calls on its own origin and the API host serves. The dev server forwards them. */
const apiPaths = ['/api', '/openai', '/mcp', '/health', '/embed'];
const apiTarget = process.env.PRISMRAG_API_URL ?? 'http://localhost:8080';

/** Largest gzip size, in bytes, of the scripts the browser must load before the shell renders. */
const initialScriptBudget = 250 * 1024;

/**
 * Fails the production build when the entry script and everything it imports statically exceed the budget.
 * Scripts that are imported dynamically (lazy feature routes) do not count.
 */
function initialScriptBudgetPlugin(limit: number): Plugin {
  return {
    name: 'prismrag:initial-script-budget',
    apply: 'build',
    generateBundle(_options, bundle) {
      const chunks = new Map(
        Object.values(bundle).flatMap((item) => (item.type === 'chunk' ? [[item.fileName, item] as const] : [])),
      );

      const initial = new Set<string>();
      const visit = (fileName: string): void => {
        const chunk = chunks.get(fileName);
        if (chunk === undefined || initial.has(fileName)) {
          return;
        }
        initial.add(fileName);
        chunk.imports.forEach(visit);
      };
      for (const chunk of chunks.values()) {
        if (chunk.isEntry) {
          visit(chunk.fileName);
        }
      }

      let size = 0;
      for (const fileName of initial) {
        size += gzipSync(chunks.get(fileName)?.code ?? '').length;
      }

      const summary = `${(size / 1024).toFixed(1)} kB gzip of a ${limit / 1024} kB budget`;
      if (size > limit) {
        this.error(`The initial scripts are ${summary}. Load feature code lazily to bring them back under it.`);
      }
      this.info(`Initial scripts: ${summary}.`);
    },
  };
}

export default defineConfig({
  plugins: [react(), initialScriptBudgetPlugin(initialScriptBudget)],
  resolve: {
    alias: { '@': path.join(projectRoot, 'src') },
  },
  server: {
    proxy: Object.fromEntries(apiPaths.map((prefix) => [prefix, { target: apiTarget, changeOrigin: true }])),
  },
});
