// A search app's page (T10.6): the results shown while the summary is still being written, the summary's citations, related searches that
// search again, a failed section told quietly beside the others, paging, a refusal said in words, and the member's page in the Context area.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { buildRequest } from '@/api/client';
import { renderApp, renderUi } from '@/test/render';
import { server, testOrigin } from '@/test/server';
import { SearchPage, searchAddress, type SearchDocument, type SearchTransport } from './SearchPage';

const route = '/api/v1/workspaces/default/apps/kb-search/search';
const transport: SearchTransport = (q, page) => buildRequest(searchAddress(route, q, page), { headers: { Accept: 'text/event-stream' } });

const encoder = new TextEncoder();
let seq = 0;
function frame(event: string, data: unknown, transient = false): string {
  seq += 1;
  return `${transient ? '' : `id: ${seq}\n`}event: ${event}\ndata: ${JSON.stringify(data)}\n\n`;
}

const sse = (text: string) => new Response(text, { headers: { 'Content-Type': 'text/event-stream' } });

function results(query: string, page = 1, documents: SearchDocument[] = [refunds], pageSize = 10) {
  return frame('results', { query, page, pageSize, documents });
}

const refunds: SearchDocument = {
  document: 'doc_refunds', documentName: 'Refund policy.pdf', dataset: 'ds_policies', hits: 2, bestScore: 0.91,
  passages: [
    { chunk: 'ch_1', text: 'Refunds are issued within 14 days.', pages: [3], positions: [], score: 0.91, url: 'https://docs.example/refunds#p3' },
    { chunk: 'ch_2', text: 'Damaged items are refunded in full.', pages: [4], positions: [], score: 0.8, url: 'javascript:alert(1)' },
  ],
};
const delivery: SearchDocument = {
  document: 'doc_delivery', documentName: 'Delivery terms.docx', dataset: 'ds_policies', hits: 1, bestScore: 0.5,
  passages: [{ chunk: 'ch_9', text: 'Parcels ship within two days.', pages: [], positions: [], score: 0.5, url: null }],
};

/** A stream the test writes, for the search route; each request is recorded. */
function heldSearch() {
  let controller: ReadableStreamDefaultController<Uint8Array> | undefined;
  const requests: URL[] = [];
  server.use(http.get(`${testOrigin}${route}`, ({ request }) => {
    requests.push(new URL(request.url));
    return new Response(new ReadableStream<Uint8Array>({ start(c) { controller = c; } }), { headers: { 'Content-Type': 'text/event-stream' } });
  }));
  return {
    requests,
    opened: () => controller !== undefined,
    send: (text: string) => controller!.enqueue(encoder.encode(text)),
    close: () => controller!.close(),
  };
}

/** A search route that answers each request at once, by what it asks. */
function answering(answer: (url: URL) => string) {
  const requests: URL[] = [];
  server.use(http.get(`${testOrigin}${route}`, ({ request }) => {
    const url = new URL(request.url);
    requests.push(url);
    return sse(answer(url));
  }));
  return requests;
}

async function searchFor(text: string) {
  const rendered = renderUi(<SearchPage transport={transport} />);
  await rendered.user.type(screen.getByRole('searchbox', { name: 'Search' }), `${text}{Enter}`);
  return rendered;
}

describe('SearchPage', () => {
  it('shows the results while the summary is still being written, then the summary with its citations', async () => {
    const stream = heldSearch();
    await searchFor('refund');
    await waitFor(() => expect(stream.opened()).toBe(true));
    expect(stream.requests[0]!.searchParams.get('q')).toBe('refund');
    expect(stream.requests[0]!.searchParams.has('page')).toBe(false);
    expect(screen.getByText('Searching…')).toBeInTheDocument();

    stream.send(results('refund'));
    const doc = await screen.findByRole('group', { name: 'Refund policy.pdf' });
    expect(doc).toHaveTextContent('2 passages · Pages 3, 4');
    expect(within(doc).getByRole('list', { name: 'Passages of Refund policy.pdf' })).toHaveTextContent('Refunds are issued within 14 days.');
    // A passage's link opens a web page; a script address is never a link.
    const links = within(doc).getAllByRole('link', { name: 'Open the source' });
    expect(links).toHaveLength(1);
    expect(links[0]).toHaveAttribute('href', 'https://docs.example/refunds#p3');

    stream.send(frame('summary.delta', { text: 'Refunds are issued ' }, true));
    const summary = await screen.findByRole('region', { name: 'Summary' });
    expect(summary).toHaveTextContent('Refunds are issued');
    expect(summary).toHaveAttribute('aria-busy', 'true');
    // The results stay while the summary streams.
    expect(screen.getByRole('group', { name: 'Refund policy.pdf' })).toBeInTheDocument();
    stream.send(frame('summary.delta', { text: 'within 14 days.' }, true));
    await waitFor(() => expect(screen.getByRole('region', { name: 'Summary' })).toHaveTextContent('Refunds are issued within 14 days.'));

    stream.send(frame('summary.completed', {
      text: 'Refunds are issued within 14 days. Damaged items are refunded in full.',
      citations: [{ start: 0, end: 34, sources: [1] }, { start: 35, end: 70, sources: [1, 2] }],
      sources: [
        { id: 1, documentName: 'Refund policy.pdf', document: 'doc_refunds', dataset: 'ds_policies', pages: [3] },
        { id: 2, documentName: null, document: 'doc_terms', dataset: 'ds_policies' },
      ],
    }));
    const done = await screen.findAllByRole('link', { name: 'Source 1: Refund policy.pdf' });
    expect(done).toHaveLength(2);
    expect(screen.getByRole('link', { name: 'Source 2: doc_terms' })).toBeInTheDocument();
    const sources = within(screen.getByRole('region', { name: 'Summary' })).getByRole('list', { name: 'Sources' });
    expect(sources).toHaveTextContent('Refund policy.pdf · Page 3');
    expect(sources).toHaveTextContent('doc_terms');
    expect(screen.getByRole('region', { name: 'Summary' })).toHaveAttribute('aria-busy', 'false');

    stream.send(frame('mindmap', { mindMap: { label: 'refund', children: [{ label: 'Timing', children: [{ label: '14 days' }] }, { label: 'Damage' }] } }));
    const map = await screen.findByRole('region', { name: 'Mind map' });
    expect(within(map).getAllByRole('listitem').map((li) => li.firstChild?.textContent)).toEqual(['refund', 'Timing', '14 days', 'Damage']);
    stream.send(frame('done', {}));
    stream.close();
    expect(await screen.findByRole('button', { name: 'Search' })).toBeEnabled();
  });

  it('searches a related search again', async () => {
    const requests = answering((url) => {
      const q = url.searchParams.get('q')!;
      return results(q, 1, q === 'refund' ? [refunds] : [delivery]) + frame('related', { queries: ['delivery times', 'returns', 42] }) + frame('done', {});
    });
    const { user } = await searchFor('refund');
    const related = await screen.findByRole('region', { name: 'Related searches' });
    expect(within(related).getAllByRole('button').map((b) => b.textContent)).toEqual(['delivery times', 'returns']);
    await user.click(within(related).getByRole('button', { name: 'delivery times' }));
    expect(await screen.findByRole('group', { name: 'Delivery terms.docx' })).toHaveTextContent('1 passage');
    expect(screen.queryByRole('group', { name: 'Refund policy.pdf' })).not.toBeInTheDocument();
    expect(requests.map((r) => r.searchParams.get('q'))).toEqual(['refund', 'delivery times']);
    expect(screen.getByRole('searchbox', { name: 'Search' })).toHaveValue('delivery times');
  });

  it('tells of a failed section quietly and shows the others', async () => {
    answering(() => results('refund')
      + frame('section.failed', { section: 'summary', code: 'studio.search.section_failed', detail: 'The summary could not be written.' })
      + frame('section.failed', { section: 'mindmap' })
      + frame('section.failed', { section: 'nonsense', code: 'x' })
      + frame('related', { queries: ['returns'] }) + frame('done', {}));
    await searchFor('refund');
    const summary = await screen.findByRole('region', { name: 'Summary' });
    expect(within(summary).getByRole('status')).toHaveTextContent('The summary could not be written this time.');
    expect(within(screen.getByRole('region', { name: 'Mind map' })).getByRole('status')).toHaveTextContent('The mind map could not be drawn this time.');
    expect(screen.getByRole('group', { name: 'Refund policy.pdf' })).toBeInTheDocument();
    expect(within(screen.getByRole('region', { name: 'Related searches' })).getByRole('button', { name: 'returns' })).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('tells of failed results, and of a search that found nothing', async () => {
    answering((url) => (url.searchParams.get('q') === 'broken'
      ? frame('section.failed', { section: 'results', code: 'studio.plane.unavailable' }) + frame('done', {})
      : results('zzz', 1, []) + frame('done', {})));
    const { user } = await searchFor('broken');
    expect(await within(await screen.findByRole('region', { name: 'Results' })).findByRole('status')).toHaveTextContent('The results could not be found this time.');
    const box = screen.getByRole('searchbox', { name: 'Search' });
    await user.clear(box);
    await user.type(box, 'zzz{Enter}');
    expect(await screen.findByText('Nothing found for “zzz”.')).toBeInTheDocument();
    expect(screen.queryByRole('navigation', { name: 'Pages of results' })).not.toBeInTheDocument();
  });

  it('asks for the next page and goes back', async () => {
    const requests = answering((url) => {
      const page = Number(url.searchParams.get('page') ?? 1);
      return (page === 1 ? results('refund', 1, [refunds, delivery], 2) : results('refund', 2, [{ ...delivery, document: 'doc_more', documentName: 'More terms.pdf' }], 2)) + frame('done', {});
    });
    const { user } = await searchFor('refund');
    const paging = await screen.findByRole('navigation', { name: 'Pages of results' });
    expect(within(paging).getByRole('button', { name: 'Previous' })).toBeDisabled();
    await waitFor(() => expect(within(paging).getByRole('button', { name: 'Next' })).toBeEnabled());
    await user.click(within(paging).getByRole('button', { name: 'Next' }));
    expect(await screen.findByRole('group', { name: 'More terms.pdf' })).toBeInTheDocument();
    expect(requests[1]!.searchParams.get('page')).toBe('2');
    expect(requests[1]!.searchParams.get('q')).toBe('refund');
    const next = screen.getByRole('navigation', { name: 'Pages of results' });
    expect(next).toHaveTextContent('Page 2');
    expect(within(next).getByRole('button', { name: 'Next' })).toBeDisabled();
    await waitFor(() => expect(within(next).getByRole('button', { name: 'Previous' })).toBeEnabled());
    await user.click(within(next).getByRole('button', { name: 'Previous' }));
    expect(await screen.findByRole('group', { name: 'Refund policy.pdf' })).toBeInTheDocument();
    expect(requests[2]!.searchParams.has('page')).toBe(false);
  });

  it('says in words that the app is not live, and searches again on Retry where it may', async () => {
    let calls = 0;
    const problem = (status: number, code: string, retryable: boolean) => HttpResponse.json(
      { type: 'about:blank', title: code, status, code, detail: code, retryable }, { status, headers: { 'Content-Type': 'application/problem+json' } });
    server.use(http.get(`${testOrigin}${route}`, () => {
      calls += 1;
      if (calls === 1) return problem(409, 'studio.app.not_live', false);
      if (calls === 2) return problem(503, 'studio.context.unavailable', true);
      return sse(results('refund') + frame('done', {}));
    }));
    const { user } = await searchFor('refund');
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('This app isn\'t available right now.');
    expect(screen.queryByRole('region', { name: 'Results' })).not.toBeInTheDocument();
    expect(within(alert).queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Search' }));
    const unavailable = await screen.findByRole('alert');
    await waitFor(() => expect(unavailable).toHaveAttribute('data-code', 'studio.context.unavailable'));
    await user.click(within(screen.getByRole('alert')).getByRole('button', { name: 'Try again' }));
    expect(await screen.findByRole('group', { name: 'Refund policy.pdf' })).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(calls).toBe(3);
  });

  it('ends a search that stops before it finished as it stands, and searches nothing for blank text', async () => {
    const requests = answering(() => results('refund'));
    const { user } = await searchFor('   ');
    expect(screen.getByRole('button', { name: 'Search' })).toBeDisabled();
    expect(screen.getByText('Type what you are looking for and press Enter.')).toBeInTheDocument();
    await user.type(screen.getByRole('searchbox', { name: 'Search' }), '{Enter}');
    expect(requests).toHaveLength(0);
    await user.type(screen.getByRole('searchbox', { name: 'Search' }), 'refund{Enter}');
    expect(await screen.findByRole('group', { name: 'Refund policy.pdf' })).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByText('Searching…')).not.toBeInTheDocument());
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('opens a member\'s search page in the Context area with the address\'s search', async () => {
    const requests = answering((url) => results(url.searchParams.get('q')!) + frame('done', {}));
    server.use(http.get(`${testOrigin}/api/v1/workspaces/default/apps/kb-search`, () => HttpResponse.json({ slug: 'kb-search', name: 'Knowledge search' })));
    renderApp('/w/default/context/search/kb-search?q=refund');
    expect(await screen.findByRole('group', { name: 'Refund policy.pdf' })).toBeInTheDocument();
    expect(requests[0]!.pathname).toBe(route);
    expect(requests[0]!.searchParams.get('q')).toBe('refund');
    expect(screen.getByRole('searchbox', { name: 'Search' })).toHaveValue('refund');
    expect(screen.queryByRole('tab', { name: 'Datasets' })).not.toBeInTheDocument();
  });
});
