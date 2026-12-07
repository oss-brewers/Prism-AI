/**
 * ESLint rules of the localisation framework (FR-ADM-013, NFR-UX-006): the static half of the pseudo-localisation
 * check, which finds in the source what the pseudo-locale shows in the browser.
 *
 * - `no-hard-coded-text`: text a person reads, written in a component instead of a resource file: JSX text with a
 *   letter in it, and a string with a letter given to an attribute a person reads or hears (`aria-label`, `title`,
 *   `placeholder`, `alt`, a field's `label` or `hint`, and the like).
 * - `no-concatenated-text`: a translated string joined to other text with `+` or in a template literal, which fixes
 *   the word order of the source language. A placeholder in the resource string is the way to put a value in it.
 * - `no-locale-default-format`: `toLocaleString`, `toLocaleDateString` and `toLocaleTimeString`, which format in the
 *   browser's language rather than the one the user chose; the formatters of `src/i18n/format.ts` do it through `Intl`.
 */

const LETTER = /\p{L}/u;

/** Attributes whose value a person reads or hears. */
const SPOKEN_ATTRIBUTES = new Set([
  'aria-label',
  'aria-description',
  'aria-roledescription',
  'aria-valuetext',
  'alt',
  'title',
  'placeholder',
  'label',
  'hint',
  'validationMessage',
  'header',
  'description',
  'content',
  'message',
]);

function hasLetter(text) {
  return LETTER.test(text);
}

/** True when an expression is a call of the translation function: `t(...)` or `i18n.t(...)`. */
function isTranslation(node) {
  if (node?.type !== 'CallExpression') {
    return false;
  }

  const callee = node.callee;
  return (
    (callee.type === 'Identifier' && callee.name === 't') ||
    (callee.type === 'MemberExpression' && callee.property.type === 'Identifier' && callee.property.name === 't')
  );
}

/** The text of a literal or template without expressions, or undefined for any other expression. */
function staticText(node) {
  if (node?.type === 'Literal' && typeof node.value === 'string') {
    return node.value;
  }

  if (node?.type === 'TemplateLiteral' && node.expressions.length === 0) {
    return node.quasis.map((quasi) => quasi.value.cooked ?? '').join('');
  }

  return undefined;
}

export const noHardCodedText = {
  meta: {
    type: 'problem',
    docs: { description: 'Disallow user-visible text that is not taken from a resource file.' },
    schema: [],
    messages: {
      text: 'Text a person reads comes from a resource file: put "{{text}}" in src/i18n/locales/en and use t().',
      attribute:
        'The {{name}} attribute is read or heard by a person: put "{{text}}" in src/i18n/locales/en and use t().',
    },
  },
  create(context) {
    return {
      JSXText(node) {
        const text = node.value.trim();
        if (hasLetter(text)) {
          context.report({ node, messageId: 'text', data: { text } });
        }
      },
      JSXAttribute(node) {
        const name = node.name.type === 'JSXIdentifier' ? node.name.name : undefined;
        if (name === undefined || !SPOKEN_ATTRIBUTES.has(name) || node.value === null) {
          return;
        }

        const value = node.value.type === 'JSXExpressionContainer' ? node.value.expression : node.value;
        const text = staticText(value);
        if (text !== undefined && hasLetter(text)) {
          context.report({ node, messageId: 'attribute', data: { name, text } });
        }
      },
      // A string rendered as a child: {'Save'}.
      'JSXExpressionContainer > Literal'(node) {
        if (node.parent.parent?.type === 'JSXElement' && typeof node.value === 'string' && hasLetter(node.value)) {
          context.report({ node, messageId: 'text', data: { text: node.value } });
        }
      },
    };
  },
};

export const noConcatenatedText = {
  meta: {
    type: 'problem',
    docs: { description: 'Disallow joining a translated string to other text.' },
    schema: [],
    messages: {
      concatenated:
        'A translated string joined to other text fixes the word order of English. Put the whole sentence in the resource file, with a placeholder for the value.',
    },
  },
  create(context) {
    return {
      BinaryExpression(node) {
        if (node.operator === '+' && (isTranslation(node.left) || isTranslation(node.right))) {
          context.report({ node, messageId: 'concatenated' });
        }
      },
      TemplateLiteral(node) {
        if (node.parent.type === 'TaggedTemplateExpression') {
          return;
        }

        const text = node.quasis.map((quasi) => quasi.value.cooked ?? '').join('');
        if (node.expressions.some(isTranslation) && hasLetter(text)) {
          context.report({ node, messageId: 'concatenated' });
        }
      },
    };
  },
};

const FORMATTERS = new Set(['toLocaleString', 'toLocaleDateString', 'toLocaleTimeString']);

export const noLocaleDefaultFormat = {
  meta: {
    type: 'problem',
    docs: { description: "Disallow formatting in the browser's language instead of the user's." },
    schema: [],
    messages: {
      format:
        "{{name}} formats in the browser's language. Use the formatters of src/i18n/format.ts (useFormat), which follow the user's language and time zone.",
    },
  },
  create(context) {
    return {
      'CallExpression > MemberExpression.callee'(node) {
        if (node.property.type === 'Identifier' && FORMATTERS.has(node.property.name)) {
          context.report({ node, messageId: 'format', data: { name: node.property.name } });
        }
      },
    };
  },
};

export default {
  meta: { name: 'prismrag-localisation' },
  rules: {
    'no-hard-coded-text': noHardCodedText,
    'no-concatenated-text': noConcatenatedText,
    'no-locale-default-format': noLocaleDefaultFormat,
  },
};
