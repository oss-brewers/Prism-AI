import path from 'node:path';
import { fileURLToPath } from 'node:url';

import js from '@eslint/js';
import { defineConfig } from 'eslint/config';
import globals from 'globals';
import tseslint from 'typescript-eslint';

const solutionRoot = path.dirname(fileURLToPath(import.meta.url));

const apiClient = 'src/Clients/prismrag-client-ts';

export default defineConfig(
  {
    ignores: [
      'artifacts/**',
      '**/bin/**',
      '**/obj/**',
      '**/dist/**',
      '**/coverage/**',
      '**/node_modules/**',
      '**/schema.d.ts',
    ],
  },

  js.configs.recommended,

  // TypeScript: strict, type-aware rules for every .ts file.
  {
    files: ['**/*.ts'],
    extends: [tseslint.configs.strictTypeChecked, tseslint.configs.stylisticTypeChecked],
    languageOptions: {
      parserOptions: { projectService: true, tsconfigRootDir: solutionRoot },
    },
    rules: {
      '@typescript-eslint/no-explicit-any': 'error',
      '@typescript-eslint/no-non-null-assertion': 'error',
      '@typescript-eslint/consistent-type-imports': ['error', { fixStyle: 'inline-type-imports' }],
      '@typescript-eslint/restrict-template-expressions': ['error', { allowNumber: true }],
    },
  },

  // The TypeScript API client: the one TypeScript of the solution, generated from the API description.
  {
    files: [`${apiClient}/src/**/*.ts`],
    languageOptions: { globals: { ...globals.browser, ...globals.node } },
  },

  // Build and tool configuration runs in Node.js.
  {
    files: ['**/*.config.{js,ts}', '**/scripts/**/*.{js,mjs}', 'build/**/*.js'],
    languageOptions: { globals: globals.node },
  },
);
