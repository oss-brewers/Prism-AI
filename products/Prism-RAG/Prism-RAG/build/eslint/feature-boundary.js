import path from 'node:path';

/**
 * ESLint rule: a feature folder may not import from another feature folder.
 *
 * Code under `src/features/<name>/` may import shared code (`components`, `canvas`, `api`, `lib`, `i18n`,
 * `theme`) and its own files, but never `src/features/<other>/`. Shared code moves out of the feature.
 * Both relative specifiers and the `@/` alias are resolved, so the rule cannot be dodged with `../`.
 */

const FEATURE_SEGMENT = /[\\/]src[\\/]features[\\/]([^\\/]+)(?:[\\/]|$)/;

/** Returns the feature a file belongs to, or undefined when it is not inside a feature folder. */
function featureOf(file) {
  return FEATURE_SEGMENT.exec(file)?.[1];
}

/** Returns the directory that the `@/` alias points to for a file: the nearest `src` folder above it. */
function sourceRootOf(file) {
  const marker = `${path.sep}src${path.sep}`;
  const index = file.lastIndexOf(marker);
  return index < 0 ? undefined : file.slice(0, index + marker.length - 1);
}

/** Resolves an import specifier to an absolute path, or undefined for a package import. */
function resolveSpecifier(file, specifier) {
  if (specifier.startsWith('.')) {
    return path.resolve(path.dirname(file), specifier);
  }
  if (specifier.startsWith('@/')) {
    const sourceRoot = sourceRootOf(file);
    return sourceRoot === undefined ? undefined : path.resolve(sourceRoot, specifier.slice(2));
  }
  return undefined;
}

export const featureBoundary = {
  meta: {
    type: 'problem',
    docs: { description: 'Disallow imports from one feature folder into another.' },
    schema: [],
    messages: {
      crossFeature:
        "Feature '{{from}}' must not import from feature '{{to}}'. Move the shared code to components, api or lib.",
    },
  },
  create(context) {
    const file = path.normalize(context.filename);
    const from = featureOf(file);
    if (from === undefined) {
      return {};
    }

    function check(node) {
      if (node?.type !== 'Literal' || typeof node.value !== 'string') {
        return;
      }
      const target = resolveSpecifier(file, node.value);
      const to = target === undefined ? undefined : featureOf(target);
      if (to !== undefined && to !== from) {
        context.report({ node, messageId: 'crossFeature', data: { from, to } });
      }
    }

    return {
      ImportDeclaration: (node) => check(node.source),
      ExportNamedDeclaration: (node) => check(node.source),
      ExportAllDeclaration: (node) => check(node.source),
      ImportExpression: (node) => check(node.source),
    };
  },
};

export default {
  meta: { name: 'prismrag' },
  rules: { 'feature-boundary': featureBoundary },
};
