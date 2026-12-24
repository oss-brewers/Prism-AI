import {
  Button,
  DrawerBody,
  DrawerHeader,
  DrawerHeaderTitle,
  OverlayDrawer,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { Dismiss24Regular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';

import type { SourceRef } from '@/api/assistants';
import { api } from '@/api/client';
import { messageOf } from '@/api/hooks';

import { nameOf, pagesOf } from './citations';

const useStyles = makeStyles({
  body: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  passage: {
    whiteSpace: 'pre-wrap',
    backgroundColor: tokens.colorPaletteYellowBackground2,
    color: tokens.colorNeutralForeground1,
    padding: tokens.spacingHorizontalS,
    borderRadius: tokens.borderRadiusMedium,
  },
  actions: { display: 'flex', columnGap: tokens.spacingHorizontalS, flexWrap: 'wrap', alignItems: 'center' },
  error: { color: tokens.colorPaletteRedForeground1 },
});

/** The address of a document's file at a page: browsers' document viewers open a PDF there. */
export function atPage(address: string, page: number | undefined): string {
  return page === undefined ? address : `${address}#page=${String(page)}`;
}

/**
 * Fetches a document's file with the caller's session and workspace, which a plain link would not send, and opens it in
 * a new tab at the page.
 */
async function openDocument(reference: SourceRef, page: number | undefined): Promise<void> {
  // The tab is opened at once, while the click still allows it, and pointed at the file once it has arrived.
  const tab = window.open('', '_blank');
  const { data } = await api.GET('/api/v1/datasets/{datasetId}/documents/{documentId}/content', {
    params: { path: { datasetId: reference.dataset, documentId: reference.document } },
    parseAs: 'blob',
  });
  if (!data) {
    tab?.close();
    throw new Error('The document has no content.');
  }

  const address = atPage(URL.createObjectURL(data), page);
  if (tab) {
    tab.opener = null;
    tab.location.href = address;
  }
}

/**
 * The source viewer, basic for Phase 4 (WP-4.10): the cited passage highlighted, with its document and pages, the
 * document opened at the first page, and the document's chunks. The overlay of the passage's boxes on the page comes
 * with the document viewer of Phase 5.
 */
export function SourceViewer({
  reference,
  onClose,
}: {
  readonly reference: SourceRef | undefined;
  readonly onClose: () => void;
}) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const [failure, setFailure] = useState<string | undefined>(undefined);
  const pages = reference ? pagesOf(reference) : [];
  return (
    <OverlayDrawer
      position="end"
      size="medium"
      open={reference !== undefined}
      onOpenChange={(_, data) => {
        if (!data.open) {
          setFailure(undefined);
          onClose();
        }
      }}
    >
      {reference ? (
        <>
          <DrawerHeader>
            <DrawerHeaderTitle
              action={
                <Button
                  appearance="subtle"
                  aria-label={t('viewer.close')}
                  icon={<Dismiss24Regular />}
                  onClick={() => {
                    setFailure(undefined);
                    onClose();
                  }}
                />
              }
            >
              {nameOf(reference)}
            </DrawerHeaderTitle>
          </DrawerHeader>
          <DrawerBody className={styles.body}>
            {pages.length > 0 ? (
              <Text>{t('citations.pages', { pages: pages.join(', '), count: pages.length })}</Text>
            ) : null}
            {reference.text ? (
              <Text as="p" className={styles.passage} aria-label={t('viewer.passage')}>
                {reference.text}
              </Text>
            ) : null}
            <div className={styles.actions}>
              <Button
                appearance="primary"
                onClick={() => {
                  setFailure(undefined);
                  openDocument(reference, pages[0]).catch((error: unknown) => {
                    setFailure(messageOf(error));
                  });
                }}
              >
                {pages[0] === undefined ? t('viewer.open') : t('viewer.openAtPage', { page: pages[0] })}
              </Button>
              <Link to={`/datasets/${reference.dataset}/documents/${reference.document}/chunks`}>
                {t('viewer.chunks')}
              </Link>
            </div>
            {failure ? <Text className={styles.error}>{failure}</Text> : null}
          </DrawerBody>
        </>
      ) : null}
    </OverlayDrawer>
  );
}
