import path from 'node:path';
import { fileURLToPath } from 'node:url';

import js from '@eslint/js';
import { defineConfig } from 'eslint/config';
import jsxA11y from 'eslint-plugin-jsx-a11y';
import reactHooks from 'eslint-plugin-react-hooks';
import globals from 'globals';
import tseslint from 'typescript-eslint';

import prismrag from './build/eslint/feature-boundary.js';
import localisation from './build/eslint/localisation.js';

const solutionRoot = path.dirname(fileURLToPath(import.meta.url));

const webApp = 'src/Web/prismrag-web';
const apiClient = 'src/Clients/prismrag-client-ts';

const directNetworkMessage =
  'Call the server through @prismrag/client (or a hook in src/api built on it), so that authentication, errors and streaming are handled in one place.';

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

  // TypeScript: strict, type-aware rules for every .ts and .tsx file.
  {
    files: ['**/*.{ts,tsx}'],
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

  // The React web client.
  {
    files: [`${webApp}/src/**/*.{ts,tsx}`],
    extends: [jsxA11y.flatConfigs.recommended],
    plugins: { 'react-hooks': reactHooks, prismrag },
    languageOptions: { globals: globals.browser },
    rules: {
      'react-hooks/rules-of-hooks': 'error',
      'react-hooks/exhaustive-deps': 'error',
      'prismrag/feature-boundary': 'error',
      'no-restricted-globals': [
        'error',
        { name: 'fetch', message: directNetworkMessage },
        { name: 'XMLHttpRequest', message: directNetworkMessage },
      ],
      'no-restricted-properties': [
        'error',
        { object: 'window', property: 'fetch', message: directNetworkMessage },
        { object: 'globalThis', property: 'fetch', message: directNetworkMessage },
        { object: 'window', property: 'XMLHttpRequest', message: directNetworkMessage },
        { object: 'globalThis', property: 'XMLHttpRequest', message: directNetworkMessage },
      ],
    },
  },

  // Text a person reads comes from the resource files, whole, and dates and numbers are formatted in the user's
  // language (FR-ADM-013, NFR-UX-006). Tests and the localisation framework itself are exempt.
  {
    files: [`${webApp}/src/**/*.{ts,tsx}`],
    ignores: [`${webApp}/src/**/*.test.{ts,tsx}`, `${webApp}/src/test/**`],
    plugins: { localisation },
    rules: {
      'localisation/no-hard-coded-text': 'error',
      'localisation/no-concatenated-text': 'error',
      'localisation/no-locale-default-format': 'error',
    },
  },

  // The canvas is one focusable element with the application role that handles its own keys: the editor owns the
  // keyboard (WP-0.8 report, section 5.2), and jsx-a11y counts the role as non-interactive.
  {
    files: [`${webApp}/src/canvas/FlowCanvas.tsx`],
    rules: {
      'jsx-a11y/no-noninteractive-element-interactions': 'off',
      'jsx-a11y/no-noninteractive-tabindex': ['error', { roles: ['application'] }],
    },
  },

  // The TypeScript API client: the one place that talks to the network.
  {
    files: [`${apiClient}/src/**/*.ts`],
    languageOptions: { globals: { ...globals.browser, ...globals.node } },
  },

  // The widget script, served as it is to the pages that embed an assistant: a plain browser script.
  {
    files: [`${webApp}/public/**/*.js`],
    languageOptions: { globals: globals.browser, sourceType: 'script' },
  },

  // Build and tool configuration runs in Node.js.
  {
    files: ['**/*.config.{js,ts}', '**/scripts/**/*.{js,mjs}', 'build/**/*.js'],
    languageOptions: { globals: globals.node },
  },
);
