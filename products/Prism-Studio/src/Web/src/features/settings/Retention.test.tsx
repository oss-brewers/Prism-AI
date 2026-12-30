// The retention against the mock server (T11.6): every kind the server keeps a setting for is shown, a save states them all (Studio replaces
// the whole of it, so one left out would be lost), and a number beyond the deployment's bound is refused on its field.
import { screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

describe('Retention', () => {
  it('shows every setting and sends them all when one changes', async () => {
    const sent: unknown[] = [];
    server.events.on('request:start', ({ request }) => { if (request.method === 'PUT' && request.url.endsWith('/retention')) void request.clone().json().then((b) => sent.push(b)); });
    const { user } = renderApp('/w/default/settings/retention');
    expect(await screen.findByRole('spinbutton', { name: /Keep uploaded files for/ })).toHaveValue(60);
    expect(screen.getByRole('spinbutton', { name: /Keep the record of webhook calls for/ })).toHaveValue(14);
    expect(screen.getByRole('spinbutton', { name: /Keep the saved revisions of drafts for/ })).toHaveValue(null);
    expect(screen.getAllByRole('spinbutton')).toHaveLength(7);
    const versions = screen.getByRole('spinbutton', { name: /Keep published versions nothing uses for/ });
    await user.type(versions, '365');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Retention saved')).toBeInTheDocument();
    server.events.removeAllListeners();
    expect(sent).toEqual([{ runsDays: 90, sessionsDays: 30, transcriptsDays: null, uploadsDays: 60, draftHistoryDays: null, webhookCallsDays: 14, versionsDays: 365 }]);
    expect(db.find('retention', 'default')).toMatchObject({ uploadsDays: 60, webhookCallsDays: 14, versionsDays: 365 });
  });

  it('places a number beyond the deployment\'s bound on its field', async () => {
    const message = 'uploadsDays is a number of days from 1 to 3650, or null to keep until deleted.';
    server.use(http.put(`${testOrigin}/api/v1/workspaces/:ws/retention`, () => HttpResponse.json(
      { code: 'studio.validation', title: 'Invalid', status: 400, detail: message, errors: [{ field: 'uploadsDays', code: 'invalid', message }] },
      { status: 400, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = renderApp('/w/default/settings/retention');
    const uploads = await screen.findByRole('spinbutton', { name: /Keep uploaded files for/ });
    await user.clear(uploads);
    await user.type(uploads, '9000');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(message)).toBeInTheDocument();
    expect(db.find('retention', 'default')).toMatchObject({ uploadsDays: 60 });
    // The refusal goes when the field changes.
    await user.clear(uploads);
    await waitFor(() => expect(screen.queryByText(message)).not.toBeInTheDocument());
  });
});
