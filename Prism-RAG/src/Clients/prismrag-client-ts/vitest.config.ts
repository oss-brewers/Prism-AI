import { defineConfig } from 'vitest/config';

export default defineConfig({
  test: {
    environment: 'node',
    coverage: {
      provider: 'v8',
      reporter: ['cobertura', 'lcov', 'text-summary'],
      reportsDirectory: '../../../artifacts/test/web/prismrag-client-ts',
      include: ['src/**'],
      exclude: ['src/**/*.d.ts', 'src/**/*.test.ts'],
    },
  },
});
