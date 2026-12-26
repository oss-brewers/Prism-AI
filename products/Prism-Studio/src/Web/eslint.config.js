// The client's lint (L10, section 2): TypeScript's recommended rules with type information, the rules of hooks, and the import zones that
// keep the structure: a feature imports no other feature, only api/client.ts calls fetch, only ui/ imports Fluent UI's components.
import js from '@eslint/js';
import reactHooks from 'eslint-plugin-react-hooks';
import globals from 'globals';
import tseslint from 'typescript-eslint';

const features = ['home', 'auth', 'solutions', 'designs', 'apps', 'chat', 'inbox', 'runs', 'catalogue', 'context', 'operate', 'settings', 'admin', 'account'];

export default tseslint.config(
  { ignores: ['dist', 'dist-mock', 'dist-analyse', 'coverage', 'node_modules', 'src/api/schema.gen.ts', 'src/api/context.gen.ts', 'public/mockServiceWorker.js', 'playwright-report', 'test-results'] },
  js.configs.recommended,
  ...tseslint.configs.recommended,
  {
    files: ['**/*.{ts,tsx}'],
    languageOptions: { globals: { ...globals.browser }, ecmaVersion: 2023 },
    plugins: { 'react-hooks': reactHooks },
    rules: {
      ...reactHooks.configs.recommended.rules,
      '@typescript-eslint/no-explicit-any': 'error',
      '@typescript-eslint/no-unused-vars': ['error', { argsIgnorePattern: '^_', varsIgnorePattern: '^_', destructuredArrayIgnorePattern: '^_' }],
      '@typescript-eslint/consistent-type-imports': 'error',
      'no-restricted-globals': ['error', { name: 'fetch', message: 'Only src/api/client.ts calls fetch (L10, section 2).' }],
      'no-restricted-imports': ['error', {
        patterns: [{ group: ['@fluentui/react-components'], message: 'Use src/ui, which composes Fluent UI into Studio\'s patterns (L10, section 4).' }],
      }],
      // Every text is a key of the catalogue (L10, section 11): no words written into JSX.
      'no-restricted-syntax': ['error',
        { selector: 'JSXText[value=/[A-Za-z]/]', message: 'Text in JSX comes from t() (L10, section 11).' },
        { selector: 'JSXAttribute[name.name=/^(aria-label|title|placeholder|alt|label)$/] > Literal[value=/[A-Za-z]/]', message: 'Text in JSX comes from t() (L10, section 11).' },
      ],
    },
  },
  { files: ['src/**/*.test.{ts,tsx}', 'src/test/**', 'e2e/**'], rules: { 'no-restricted-syntax': 'off' } },
  { files: ['src/api/client.ts', 'src/api/sse.ts', 'src/test/**', 'src/mocks/**', 'e2e/**'], rules: { 'no-restricted-globals': 'off' } },
  { files: ['src/ui/**', 'src/app/**', 'src/test/**', 'src/embed.tsx'], rules: { 'no-restricted-imports': 'off' } },
  ...features.map((feature) => ({
    files: [`src/features/${feature}/**`],
    rules: {
      'no-restricted-imports': ['error', {
        patterns: [
          { group: ['@fluentui/react-components'], message: 'Use src/ui (L10, section 4).' },
          { group: features.filter((f) => f !== feature).flatMap((f) => [`@/features/${f}`, `@/features/${f}/*`, `../${f}/*`, `../../features/${f}/*`]), message: 'A feature imports no other feature (L10, section 2).' },
        ],
      }],
    },
  })),
  { files: ['*.config.{js,ts}', 'scripts/**'], languageOptions: { globals: { ...globals.node } } },
);
