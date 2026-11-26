import { defineConfig, mergeConfig } from 'vitest/config';

import viteConfig from './vite.config.ts';

export default mergeConfig(
  viteConfig,
  defineConfig({
    test: {
      environment: 'jsdom',
      setupFiles: ['./src/test/setup.ts'],
      // A journey through a page with several requests and dialogs takes seconds under coverage.
      testTimeout: 20_000,
      coverage: {
        provider: 'v8',
        reporter: ['cobertura', 'lcov', 'text-summary'],
        reportsDirectory: '../../../artifacts/test/web/prismrag-web',
        include: ['src/**'],
        exclude: ['src/test/**', 'src/**/*.d.ts', 'src/**/*.test.{ts,tsx}', 'src/main.tsx'],
        thresholds: { lines: 80, branches: 70 },
      },
    },
  }),
);
