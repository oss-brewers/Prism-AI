/// <reference types="vitest/config" />
import { rmSync } from 'node:fs';
import { fileURLToPath, URL } from 'node:url';
import react from '@vitejs/plugin-react';
import { defineConfig, loadEnv, type Plugin } from 'vite';

// The mock server's worker lives in public/ for development; a production build does not ship it (L10, section 12).
function withoutMockWorker(): Plugin {
  let outDir = 'dist';
  let keep = false;
  return {
    name: 'prism-studio:without-mock-worker',
    apply: 'build',
    configResolved(config) {
      outDir = config.build.outDir;
      keep = config.mode === 'mock';
    },
    closeBundle() {
      // The mock-mode build (for the timed browser journey) keeps its worker; a production build never ships it.
      if (keep) return;
      rmSync(fileURLToPath(new URL(`./${outDir}/mockServiceWorker.js`, import.meta.url)), { force: true });
    },
  };
}

// Two entries (L10, section 1): the application and the embedded chat. In development the API is proxied to the host, or, in the mode
// "mock", answered by the mock server in the page (L10, section 10).
export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), 'VITE_');
  const host = env.VITE_STUDIO_HOST ?? 'http://localhost:5080';
  return {
    plugins: [react(), withoutMockWorker()],
    resolve: { alias: { '@': fileURLToPath(new URL('./src', import.meta.url)) } },
    define: {
      // A production build carries no development credential (L10, section 12).
      __STUDIO_DEV_CREDENTIAL__: JSON.stringify(mode === 'production' ? false : true),
    },
    // The modules the client imports only when first needed (the canvas, the code themes) are bundled up front in development, so that
    // the first page that asks for one does not make the server reload every open page (the browser tier runs pages in parallel).
    optimizeDeps: {
      include: ['@xyflow/react', '@dagrejs/dagre', 'shiki/core', 'shiki/engine/javascript', 'shiki/themes/github-light-high-contrast.mjs', 'shiki/themes/github-dark-high-contrast.mjs',
        'shiki/langs/bash.mjs', 'shiki/langs/csharp.mjs', 'shiki/langs/http.mjs', 'shiki/langs/javascript.mjs', 'shiki/langs/json.mjs', 'shiki/langs/markdown.mjs', 'shiki/langs/python.mjs', 'shiki/langs/sql.mjs', 'shiki/langs/typescript.mjs', 'shiki/langs/xml.mjs', 'shiki/langs/yaml.mjs'],
    },
    server: {
      port: 5173,
      // The mock server reads the shared canvas fixtures (tests/fixtures/canvas) beside the client.
      fs: { allow: ['.', '../../tests/fixtures'] },
      proxy: mode === 'mock' ? {} : {
        '/api': { target: host, changeOrigin: false },
        '/.well-known': { target: host, changeOrigin: false },
        '/openapi': { target: host, changeOrigin: false },
        '/health': { target: host, changeOrigin: false },
      },
    },
    build: {
      target: 'es2023',
      sourcemap: true,
      rollupOptions: {
        input: { app: fileURLToPath(new URL('./index.html', import.meta.url)), embed: fileURLToPath(new URL('./embed.html', import.meta.url)) },
      },
    },
    test: {
      environment: 'jsdom',
      globals: true,
      setupFiles: ['./src/test/setup.ts'],
      include: ['src/**/*.test.{ts,tsx}'],
      css: false,
      // Component tests run the accessibility checker and load lazy areas through the transform; under the whole suite's load that takes time.
      testTimeout: 45_000,
      // One race of undici with MSW's socket interceptor, not of Studio's code: a request aborted as a test leaves a screen can still see
      // its response end, and undici asserts it was not aborted. Every other unhandled error fails the run.
      onUnhandledError: (error) => !(error.message.includes('assert(!this.aborted)') && (error.stack ?? '').includes('undici')),
      coverage: { provider: 'v8', reporter: ['text-summary', 'cobertura'], include: ['src/**/*.{ts,tsx}'], exclude: ['src/**/*.test.{ts,tsx}', 'src/api/schema.gen.ts', 'src/mocks/**', 'src/test/**'] },
    },
  };
});
