import { ApiError } from '@prismrag/client';
import { QueryClientProvider } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { describe, expect, it } from 'vitest';

import { createQueryClient } from '@/app/AppProviders';
import { answer, problem, signedIn } from '@/test/api';

import { fieldErrors, messageOf, readSession, useApiKeys, useInvitations, useMembers } from './hooks';

function wrapper({ children }: { readonly children: ReactNode }) {
  return <QueryClientProvider client={createQueryClient()}>{children}</QueryClientProvider>;
}

describe('ApiHooksTests', () => {
  it('reads field errors from an ApiError only', () => {
    expect(
      fieldErrors(new ApiError(400, 'validation.failed', 'Check the fields.', { name: ['Enter a name.'], scopes: [] })),
    ).toEqual({
      name: 'Enter a name.',
      scopes: '',
    });
    expect(fieldErrors(new Error('boom'))).toEqual({});
    expect(fieldErrors(undefined)).toEqual({});
  });

  it('gives the message of any error', () => {
    expect(messageOf(new ApiError(404, 'workspace.not_found', 'There is no such workspace.'))).toBe(
      'There is no such workspace.',
    );
    expect(messageOf('plain text')).toBe('plain text');
  });

  it('reads no session as null, and passes on any other failure', async () => {
    signedIn(null);
    await expect(readSession()).resolves.toBeNull();

    answer('get', '/api/v1/me', () => problem(503, 'service.unavailable', 'The database is not reachable.'));
    await expect(readSession()).rejects.toMatchObject({ status: 503, code: 'service.unavailable' });
  });

  it('reads an empty answer as an empty list', async () => {
    signedIn();
    for (const path of ['/api/v1/api-keys', '/api/v1/workspaces/ws_1/members', '/api/v1/workspaces/ws_1/invitations']) {
      answer('get', path, () => new Response(null, { status: 200 }));
    }

    const keys = renderHook(() => useApiKeys(), { wrapper });
    const members = renderHook(() => useMembers('ws_1'), { wrapper });
    const invitations = renderHook(() => useInvitations('ws_1'), { wrapper });

    await waitFor(() => {
      expect(keys.result.current.data).toEqual([]);
      expect(members.result.current.data).toEqual([]);
      expect(invitations.result.current.data).toEqual([]);
    });
  });
});
