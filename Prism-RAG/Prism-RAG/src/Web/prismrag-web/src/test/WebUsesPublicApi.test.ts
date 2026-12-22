// @vitest-environment node
import { ESLint } from 'eslint';
import { beforeAll, describe, expect, it } from 'vitest';

/**
 * The web client reaches the server only through `@prismrag/client`, and features do not import one another
 * (FR-API-001). The repository's own lint configuration is run against fixture sources placed, by path, inside a
 * feature folder, so these tests fail if the rules are switched off or no longer apply to feature code.
 */
describe('WebUsesPublicApiTests', () => {
  // Runs from the workspace folder; ESLint finds the solution's configuration above it. The fixture exists only as
  // text, so the type-aware parser is told to accept its path, with the web app's compiler options; every rule is
  // the repository's own.
  const eslint = new ESLint({
    overrideConfig: {
      files: ['**/*.{ts,tsx}'],
      languageOptions: {
        parserOptions: {
          projectService: {
            allowDefaultProject: ['src/Web/prismrag-web/src/features/fixture/*.tsx'],
            defaultProject: 'src/Web/prismrag-web/tsconfig.app.json',
          },
        },
      },
    },
  });

  async function rulesBrokenBy(source: string) {
    const [result] = await eslint.lintText(source, { filePath: 'src/features/fixture/Fixture.tsx' });
    const messages = result?.messages ?? [];
    const fatal = messages.find((message) => message.fatal === true);
    if (fatal) {
      throw new Error(fatal.message);
    }

    return messages.map((message) => message.ruleId);
  }

  // The first lint builds the type-aware parser's program of the whole web app, which on a loaded machine took longer
  // than a test's bound and failed whichever test came first. It is built here, once, under a bound of its own.
  beforeAll(async () => {
    await rulesBrokenBy('export const warm = 1;\n');
  }, 300_000);

  it('rejects a direct fetch, however it is reached', async () => {
    const broken = await rulesBrokenBy(
      [
        "export const a = () => fetch('/api/v1/me');",
        "export const b = () => window.fetch('/api/v1/me');",
        "export const c = () => globalThis.fetch('/api/v1/me');",
        'export const d = () => new XMLHttpRequest();',
        '',
      ].join('\n'),
    );

    expect(broken.filter((rule) => rule === 'no-restricted-globals')).toHaveLength(2);
    expect(broken.filter((rule) => rule === 'no-restricted-properties')).toHaveLength(2);
  }, 60_000);

  it('rejects an import from another feature, by alias or relative path', async () => {
    const broken = await rulesBrokenBy(
      [
        "export { SignInPage } from '@/features/auth/AuthPages';",
        "export { ProfilePage } from '../settings/SettingsPages';",
        '',
      ].join('\n'),
    );

    expect(broken.filter((rule) => rule === 'prismrag/feature-boundary')).toHaveLength(2);
  }, 60_000);

  it('accepts a feature that calls the server through the client hooks and shared components', async () => {
    const broken = await rulesBrokenBy(
      [
        "export { useSession } from '@/api/hooks';",
        "export { EmptyState } from '@/components';",
        "export { createPrismRagClient } from '@prismrag/client';",
        '',
      ].join('\n'),
    );

    expect(broken).toEqual([]);
  }, 60_000);
});
