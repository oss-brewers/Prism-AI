import { makeStyles, tokens } from '@fluentui/react-components';
import { memo, useEffect, useState, type ComponentPropsWithoutRef, type ReactNode } from 'react';
import Markdown, { type Components } from 'react-markdown';
import rehypeSanitize, { defaultSchema } from 'rehype-sanitize';
import remarkGfm from 'remark-gfm';

import { useTheme } from '@/app/theme';

import { highlight, type HighlightedToken } from './highlight';

const useStyles = makeStyles({
  markdown: {
    overflowWrap: 'anywhere',
    '& p': { marginTop: 0, marginBottom: tokens.spacingVerticalS },
    '& table': { borderCollapse: 'collapse', marginBottom: tokens.spacingVerticalS },
    '& th, & td': {
      border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke1}`,
      padding: `${tokens.spacingVerticalXXS} ${tokens.spacingHorizontalS}`,
    },
    '& pre': {
      overflowX: 'auto',
      padding: tokens.spacingHorizontalS,
      borderRadius: tokens.borderRadiusMedium,
      backgroundColor: tokens.colorNeutralBackground3,
    },
    '& code': { fontFamily: tokens.fontFamilyMonospace },
  },
});

/** Where a citation's chip goes in the text: private-use characters no answer contains, around its source numbers. */
const chipStart = '';
const chipEnd = '';
const chipPattern = /([\d,]+)/g;

/** A cited span of the text, by its offsets in it, with the numbers of its sources. */
export interface CitedSpan {
  readonly end: number;
  readonly sources: readonly number[];
}

/** The text with a chip mark at the end of each cited span; a span outside the text is left out. */
export function withChips(text: string, citations: readonly CitedSpan[]): string {
  const ends = [...citations]
    .filter((citation) => citation.end >= 0 && citation.end <= text.length && citation.sources.length > 0)
    .sort((left, right) => right.end - left.end);
  let marked = text;
  for (const citation of ends) {
    marked = `${marked.slice(0, citation.end)}${chipStart}${citation.sources.join(',')}${chipEnd}${marked.slice(citation.end)}`;
  }

  return marked;
}

/** The nodes of the rendered tree this view changes; the rest pass through as they are. */
interface TreeNode {
  type: string;
  value?: string;
  tagName?: string;
  properties?: Record<string, unknown>;
  children?: TreeNode[];
}

/**
 * Turns each chip mark into a `sup` the chip renders in, after the tree is sanitised, so that only this view makes
 * one. A mark inside code is removed, as code carries no citation.
 */
function rehypeChips() {
  const visit = (node: TreeNode, inCode: boolean) => {
    if (!node.children) {
      return;
    }

    const code = inCode || node.tagName === 'code' || node.tagName === 'pre';
    node.children = node.children.flatMap((child): TreeNode[] => {
      if (child.type !== 'text' || !child.value?.includes(chipStart)) {
        visit(child, code);
        return [child];
      }

      if (code) {
        return [{ ...child, value: child.value.replace(chipPattern, '') }];
      }

      const parts: TreeNode[] = [];
      let last = 0;
      for (const match of child.value.matchAll(chipPattern)) {
        if (match.index > last) {
          parts.push({ type: 'text', value: child.value.slice(last, match.index) });
        }

        parts.push({ type: 'element', tagName: 'sup', properties: { dataSources: match[1] }, children: [] });
        last = match.index + match[0].length;
      }

      if (last < child.value.length) {
        parts.push({ type: 'text', value: child.value.slice(last) });
      }

      return parts;
    });
  };
  return (tree: TreeNode) => {
    visit(tree, false);
  };
}

/** Raw HTML in the Markdown becomes text (design 08 §4.1): a tag in an answer is shown as written, never rendered. */
function remarkHtmlAsText() {
  const visit = (node: TreeNode) => {
    if (node.type === 'html') {
      node.type = 'text';
      return;
    }

    node.children?.forEach(visit);
  };
  return (tree: TreeNode) => {
    visit(tree);
  };
}

/** The allow-list of the rendered tree (design 08 §4.1): the sanitiser's defaults, which drop scripts, handlers and unsafe links. */
const schema = defaultSchema;

function CodeBlock({ language, code }: { readonly language: string; readonly code: string }) {
  const dark = useTheme((state) => state.dark);
  const [lines, setLines] = useState<readonly (readonly HighlightedToken[])[] | undefined>(undefined);
  useEffect(() => {
    let current = true;
    highlight(code, language, dark).then(
      (highlighted) => {
        if (current) setLines(highlighted);
      },
      () => {
        // A grammar that does not load leaves the code plain.
      },
    );
    return () => {
      current = false;
    };
  }, [code, language, dark]);

  return (
    <code className={`language-${language}`} data-highlighted={lines ? 'true' : 'false'}>
      {lines
        ? lines.map((line, index) => (
            <span key={index}>
              {line.map((token, part) => (
                <span key={part} style={token.color ? { color: token.color } : undefined}>
                  {token.content}
                </span>
              ))}
              {index < lines.length - 1 ? '\n' : null}
            </span>
          ))
        : code}
    </code>
  );
}

function textOf(children: ReactNode): string {
  if (typeof children === 'string' || typeof children === 'number') {
    return String(children);
  }

  if (Array.isArray(children)) {
    return children.map((child: ReactNode) => textOf(child)).join('');
  }

  return '';
}

export interface MarkdownViewProps {
  /** The Markdown to render. */
  readonly text: string;
  /** The cited spans, whose chips go at their ends; the offsets are those of `text`. */
  readonly citations?: readonly CitedSpan[];
  /** Renders the chip of a span's sources. */
  readonly renderCitation?: (sources: readonly number[]) => ReactNode;
}

/**
 * Markdown rendered safely (design 08 §4.1): GitHub-flavoured Markdown with tables, sanitised against an allow-list;
 * raw HTML is shown as text, links open in a new tab without access to this page, and code blocks are highlighted
 * once their grammar has loaded. Citation chips go at the end of their spans.
 */
export const MarkdownView = memo(function MarkdownView({ text, citations, renderCitation }: MarkdownViewProps) {
  const styles = useStyles();
  const components: Components = {
    a: ({ href, children }: ComponentPropsWithoutRef<'a'>) =>
      href ? (
        <a href={href} target="_blank" rel="noopener noreferrer">
          {children}
        </a>
      ) : (
        <span>{children}</span>
      ),
    code: ({ className, children }: ComponentPropsWithoutRef<'code'>) => {
      const language = /language-([\w#+-]+)/.exec(className ?? '')?.[1];
      return language ? (
        <CodeBlock language={language} code={textOf(children).replace(/\n$/, '')} />
      ) : (
        <code className={className}>{children}</code>
      );
    },
    sup: (props: ComponentPropsWithoutRef<'sup'> & { readonly 'data-sources'?: string }) => {
      const sources = props['data-sources'];
      if (sources === undefined) {
        return <sup>{props.children}</sup>;
      }

      const numbers = sources.split(',').map(Number);
      return <>{renderCitation ? renderCitation(numbers) : null}</>;
    },
  };

  return (
    <div className={styles.markdown}>
      <Markdown
        remarkPlugins={[remarkGfm, remarkHtmlAsText]}
        rehypePlugins={[[rehypeSanitize, schema], rehypeChips]}
        components={components}
      >
        {citations && citations.length > 0 ? withChips(text, citations) : text}
      </Markdown>
    </div>
  );
});
