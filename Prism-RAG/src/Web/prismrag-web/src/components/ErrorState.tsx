import { MessageBar, MessageBarActions, MessageBarBody, MessageBarTitle, Text } from '@fluentui/react-components';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';

import { messageOf } from '@/api/hooks';

/** What an answer of the API that failed says about itself: its status, its code and the trace id of the request. */
interface Problem {
  readonly status: number;
  readonly code: string;
  readonly traceId: string | undefined;
}

function problemOf(error: unknown): Problem | undefined {
  if (error === null || typeof error !== 'object') {
    return undefined;
  }

  const { status, code, traceId } = error as Partial<Record<keyof Problem, unknown>>;
  return typeof status === 'number' && typeof code === 'string'
    ? { status, code, traceId: typeof traceId === 'string' ? traceId : undefined }
    : undefined;
}

export type NextStep =
  | 'network'
  | 'unauthenticated'
  | 'forbidden'
  | 'notFound'
  | 'conflict'
  | 'validation'
  | 'tooLarge'
  | 'rateLimited'
  | 'unavailable'
  | 'server';

/** What a person can do about a failure of the API, by its status (product 04, section 3, rule 10). */
export function nextStepOf(error: unknown): NextStep | undefined {
  const problem = problemOf(error);
  if (problem === undefined) {
    return undefined;
  }

  switch (problem.status) {
    case 0:
      return 'network';
    case 401:
      return 'unauthenticated';
    case 403:
      return 'forbidden';
    case 404:
      return 'notFound';
    case 409:
    case 412:
      return 'conflict';
    case 400:
    case 422:
      return 'validation';
    case 413:
      return 'tooLarge';
    case 429:
      return 'rateLimited';
    case 502:
    case 503:
    case 504:
      return 'unavailable';
    default:
      return problem.status >= 500 ? 'server' : undefined;
  }
}

interface ErrorStateProps {
  /** What failed, in the page's words. */
  readonly title: string;
  /** What happened, when the page says it itself; otherwise the error's own message. */
  readonly message?: string;
  /** The error, whose message, next step and trace id are shown. */
  readonly error?: unknown;
  /** What the person can do about it at once, such as reloading. */
  readonly actions?: ReactNode;
}

/**
 * What a page shows when something failed (NFR-UX-005, product 04, section 3, rule 10): what failed, what happened,
 * what to do next, and the trace id to quote to support. It is announced when it appears.
 */
export function ErrorState({ title, message, error, actions }: ErrorStateProps) {
  const { t } = useTranslation('common');
  const next = nextStepOf(error);
  const traceId = problemOf(error)?.traceId;
  const said = message ?? (error === undefined ? '' : messageOf(error));
  return (
    <MessageBar intent="error" layout="multiline" role="alert">
      <MessageBarBody>
        <MessageBarTitle>{title}</MessageBarTitle>
        {said ? (
          <Text as="p" block>
            {said}
          </Text>
        ) : null}
        {next ? (
          <Text as="p" block>
            {t(`error.next.${next}`)}
          </Text>
        ) : null}
        {traceId ? (
          <Text as="p" block size={200}>
            {t('error.traceId', { id: traceId })}
          </Text>
        ) : null}
      </MessageBarBody>
      {actions ? <MessageBarActions>{actions}</MessageBarActions> : null}
    </MessageBar>
  );
}
