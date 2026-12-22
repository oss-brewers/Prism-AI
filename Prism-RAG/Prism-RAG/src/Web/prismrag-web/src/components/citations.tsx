import { Button, Popover, PopoverSurface, PopoverTrigger, Text, makeStyles, tokens } from '@fluentui/react-components';
import { useTranslation } from 'react-i18next';

import type { SourceRef } from '@/api/assistants';

const useStyles = makeStyles({
  chip: {
    minWidth: 'auto',
    height: 'auto',
    padding: `0 ${tokens.spacingHorizontalXXS}`,
    marginLeft: tokens.spacingHorizontalXXS,
    fontSize: tokens.fontSizeBase100,
    lineHeight: tokens.lineHeightBase100,
    verticalAlign: 'super',
  },
  popover: { maxWidth: '420px', display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalS },
  passage: {
    whiteSpace: 'pre-wrap',
    maxHeight: '240px',
    overflowY: 'auto',
    borderLeft: `${tokens.strokeWidthThick} solid ${tokens.colorBrandStroke1}`,
    paddingLeft: tokens.spacingHorizontalS,
  },
  list: { margin: 0, paddingLeft: tokens.spacingHorizontalL },
});

const number = (value: number | string) => (typeof value === 'number' ? value : Number(value));

/** The pages of a source, for reading; empty for a source without pages. */
export function pagesOf(reference: SourceRef): readonly number[] {
  return reference.pages.map(number);
}

/** The name of a source's document, or its id when it has none. */
export function nameOf(reference: SourceRef): string {
  return reference.documentName ?? reference.document;
}

/** What hovering a chip shows (FR-CHAT-007): the passage, its document and its pages. */
export function CitationPopover({ reference }: { readonly reference: SourceRef }) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const pages = pagesOf(reference);
  return (
    <div className={styles.popover}>
      <Text weight="semibold">{nameOf(reference)}</Text>
      {pages.length > 0 ? (
        <Text size={200}>{t('citations.pages', { pages: pages.join(', '), count: pages.length })}</Text>
      ) : null}
      {reference.text ? (
        <Text as="p" className={styles.passage}>
          {reference.text}
        </Text>
      ) : (
        <Text size={200}>{t('citations.noPassage')}</Text>
      )}
    </div>
  );
}

export interface CitationChipProps {
  /** The source's number, as the answer cites it. */
  readonly source: number;
  /** The source, or undefined when the answer names one it was not given. */
  readonly reference: SourceRef | undefined;
  /** Opens the source viewer at the source. */
  readonly onOpen: (reference: SourceRef) => void;
}

/**
 * A numbered chip at the end of a cited span (FR-CHAT-007): hovering or focusing it shows the passage, document and
 * page, and choosing it opens the source.
 */
export function CitationChip({ source, reference, onOpen }: CitationChipProps) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  if (!reference) {
    return null;
  }

  return (
    <Popover openOnHover withArrow mouseLeaveDelay={200} positioning="above">
      <PopoverTrigger disableButtonEnhancement>
        <Button
          size="small"
          appearance="outline"
          className={styles.chip}
          aria-label={t('citations.chip', { number: source, name: nameOf(reference) })}
          onClick={() => {
            onOpen(reference);
          }}
        >
          {source}
        </Button>
      </PopoverTrigger>
      <PopoverSurface aria-label={t('citations.source', { number: source })}>
        <CitationPopover reference={reference} />
      </PopoverSurface>
    </Popover>
  );
}

/** The chips of one span's sources, in order. */
export function CitationChips({
  sources,
  references,
  onOpen,
}: {
  readonly sources: readonly number[];
  readonly references: readonly SourceRef[];
  readonly onOpen: (reference: SourceRef) => void;
}) {
  return (
    <>
      {sources.map((source) => (
        <CitationChip
          key={source}
          source={source}
          reference={references.find((reference) => number(reference.id) === source)}
          onOpen={onOpen}
        />
      ))}
    </>
  );
}

/** The sources an answer cites, numbered as its chips are, each opening the source viewer. */
export function SourceList({
  references,
  onOpen,
}: {
  readonly references: readonly SourceRef[];
  readonly onOpen: (reference: SourceRef) => void;
}) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  if (references.length === 0) {
    return null;
  }

  return (
    <section aria-label={t('citations.sources')}>
      <Text weight="semibold">{t('citations.sources')}</Text>
      <ol className={styles.list}>
        {references.map((reference) => {
          const pages = pagesOf(reference);
          return (
            <li key={reference.id} value={number(reference.id)}>
              <Button
                appearance="transparent"
                size="small"
                onClick={() => {
                  onOpen(reference);
                }}
              >
                {nameOf(reference)}
              </Button>
              {pages.length > 0 ? (
                <Text size={200}>{t('citations.pages', { pages: pages.join(', '), count: pages.length })}</Text>
              ) : null}
            </li>
          );
        })}
      </ol>
    </section>
  );
}
