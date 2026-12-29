// Text that others wrote (a model's answer, a document, a description), rendered inert (L10, section 12; STU-SEC-6, STU-GOV-5): raw HTML is
// dropped; only a fixed list of elements and attributes survives the sanitiser; links open in a new tab without opener or referrer and only
// to web and mail addresses; images are not loaded; headings are demoted so that the page keeps its one h1. Nothing sets HTML from a string.
// GitHub's tables, strikethrough and task lists are read (remark-gfm, loaded on first use so that the entry bundles stay within their budget),
// within the same list of elements.
import { Link, makeStyles, tokens } from '@fluentui/react-components';
import { useEffect, useState } from 'react';
import type { Element, ElementContent } from 'hast';
import Markdown, { defaultUrlTransform, type Components, type Options as MarkdownOptions } from 'react-markdown';
import rehypeSanitize, { defaultSchema, type Options as SanitizeSchema } from 'rehype-sanitize';
import { CodeBlock } from './CodeBlock';

export const allowedElements = [
  'p', 'br', 'hr', 'em', 'strong', 'del', 'code', 'pre', 'blockquote', 'ul', 'ol', 'li', 'a', 'h1', 'h2', 'h3', 'h4', 'h5', 'h6',
  'table', 'thead', 'tbody', 'tr', 'th', 'td', 'sup', 'sub',
] as const;

const schema: SanitizeSchema = {
  ...defaultSchema,
  tagNames: [...allowedElements],
  attributes: {
    a: ['href', 'title'],
    code: [['className', /^language-[\w#+-]+$/]],
    ol: ['start'],
    th: ['align'],
    td: ['align'],
  },
  protocols: { href: ['http', 'https', 'mailto'] },
  clobberPrefix: 'md-',
  strip: ['script', 'style', 'iframe', 'object', 'embed', 'template', 'noscript', 'svg', 'math'],
};

function safeUrl(url: string): string {
  const transformed = defaultUrlTransform(url);
  return /^(https?:|mailto:)/i.test(transformed) ? transformed : '';
}

function textOf(node: ElementContent | Element): string {
  if (node.type === 'text') return node.value;
  if (node.type === 'element') return node.children.map(textOf).join('');
  return '';
}

const useStyles = makeStyles({
  root: {
    overflowWrap: 'anywhere', lineHeight: tokens.lineHeightBase400, maxWidth: '72ch',
    '& p': { marginBlock: tokens.spacingVerticalS },
    '& table': { borderCollapse: 'collapse', display: 'block', overflowX: 'auto' },
    '& th, & td': { border: `1px solid ${tokens.colorNeutralStroke2}`, padding: `${tokens.spacingVerticalXXS} ${tokens.spacingHorizontalS}` },
    '& blockquote': { marginInline: 0, paddingInlineStart: tokens.spacingHorizontalM, borderLeft: `3px solid ${tokens.colorNeutralStroke1}` },
    '& :not(pre) > code': { fontFamily: tokens.fontFamilyMonospace, backgroundColor: tokens.colorNeutralBackground3, paddingInline: '2px', borderRadius: tokens.borderRadiusSmall },
  },
});

const components: Components = {
  a: ({ href, children }) => {
    const url = safeUrl(href ?? '');
    return url === '' ? <span>{children}</span> : <Link href={url} target="_blank" rel="noopener noreferrer nofollow" referrerPolicy="no-referrer" inline>{children}</Link>;
  },
  h1: ({ children }) => <h3>{children}</h3>,
  h2: ({ children }) => <h4>{children}</h4>,
  h3: ({ children }) => <h5>{children}</h5>,
  h4: ({ children }) => <h6>{children}</h6>,
  h5: ({ children }) => <h6>{children}</h6>,
  h6: ({ children }) => <h6>{children}</h6>,
  pre: ({ node }) => {
    const code = node?.children.find((c): c is Element => c.type === 'element' && c.tagName === 'code');
    const className = code?.properties.className;
    const language = (Array.isArray(className) ? className : []).map(String).find((c) => c.startsWith('language-'))?.slice('language-'.length) ?? '';
    return <CodeBlock code={code ? textOf(code).replace(/\n$/, '') : ''} language={language} />;
  },
};

type Plugins = NonNullable<MarkdownOptions['remarkPlugins']>;

// remark-gfm, once loaded: shared by every MarkdownView of the page.
let gfm: Plugins | undefined;
let loading: Promise<Plugins> | undefined;

function loadGfm(): Promise<Plugins> {
  loading ??= import('remark-gfm').then((module) => (gfm = [module.default]));
  return loading;
}

export function MarkdownView({ children }: { children: string }) {
  const styles = useStyles();
  const [plugins, setPlugins] = useState<Plugins>(gfm ?? []);
  useEffect(() => {
    if (gfm) return undefined;
    let live = true;
    void loadGfm().then((loaded) => {
      if (live) setPlugins(loaded);
    });
    return () => {
      live = false;
    };
  }, []);
  return (
    <div className={styles.root}>
      <Markdown skipHtml remarkPlugins={plugins} rehypePlugins={[[rehypeSanitize, schema]]} components={components} urlTransform={safeUrl}
        allowedElements={[...allowedElements]} unwrapDisallowed>
        {children}
      </Markdown>
    </div>
  );
}
