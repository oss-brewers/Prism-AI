// Citations of an answer whose agent has knowledge (T10.5): each source a numbered chip with its document and page; a chip of a passage that a
// context binding holds opens the source viewer, the Context area's document, at the cited passage and its page; a source with an address of its
// own opens that; the embedded page, which has no viewer, shows the chip alone.
import { screen, within } from '@testing-library/react';
import { useLocation, useNavigate } from 'react-router';
import { describe, expect, it } from 'vitest';
import type { ChatMessage } from '@/api/pending';
import { renderApp, renderUi } from '@/test/render';
import { contextSourceLink, Conversation, type ChatTransport } from './Conversation';

const transport: ChatTransport = { send: () => () => new Request('http://localhost/never') };

const answer: ChatMessage = {
  id: 'msg_1', role: 'assistant', text: 'Damaged items are refunded in full.', at: new Date().toISOString(),
  citations: {
    citations: [{ start: 0, end: 35, sources: [1] }],
    sources: [
      { id: '1', kind: 'corpus', documentName: 'Refund policy.pdf', pages: [3], binding: 'main', dataset: 'ds_policies', document: 'doc_refunds', chunkId: 'ch_2' },
      { id: '2', kind: 'web', documentName: 'Carrier terms', link: 'https://carrier.example/terms' },
    ],
  },
};

function ChatWithViewer({ viewer }: { viewer: boolean }) {
  const navigate = useNavigate();
  const location = useLocation();
  return (
    <div style={{ height: 600 }}>
      <Conversation transport={transport} history={[answer]}
        {...(viewer ? { sourceLink: (s) => contextSourceLink('default', s), openSource: (href) => void navigate(href) } : {})} />
      <output aria-label="Location">{location.pathname + location.search}</output>
    </div>
  );
}

describe('Citations', () => {
  it('opens the source viewer at the cited passage and its page from a chip', async () => {
    const { user } = renderUi(<ChatWithViewer viewer />);
    const sources = screen.getByRole('list', { name: 'Sources' });
    const chip = within(sources).getByRole('link', { name: /Refund policy\.pdf/ });
    expect(chip).toHaveTextContent('p. 3');
    expect(chip).toHaveAttribute('href', '/w/default/context/datasets/ds_policies/documents/doc_refunds?binding=main&passage=ch_2&page=3');
    expect(chip).not.toHaveAttribute('target');
    await user.click(chip);
    expect(screen.getByRole('status', { name: 'Location' })).toHaveTextContent('/w/default/context/datasets/ds_policies/documents/doc_refunds?binding=main&passage=ch_2&page=3');
    expect(within(sources).getByRole('link', { name: /Carrier terms/ })).toHaveAttribute('target', '_blank');
  });

  it('shows the chips without a viewer where the host has none', () => {
    renderUi(<ChatWithViewer viewer={false} />);
    const sources = screen.getByRole('list', { name: 'Sources' });
    expect(within(sources).queryByRole('link', { name: /Refund policy\.pdf/ })).toBeNull();
    expect(sources).toHaveTextContent('Refund policy.pdf');
  });

  it('opens a document at the cited page when its passage is not given', async () => {
    renderApp('/w/default/context/datasets/ds_policies/documents/doc_refunds?page=2');
    const passages = await screen.findByRole('list', { name: 'Passages' });
    const current = within(passages).getAllByRole('listitem').find((li) => li.getAttribute('aria-current') === 'location')!;
    expect(current).toHaveTextContent('Refunds are issued within 14 days');
  });

  it('links a source only when it is a passage of a context binding', () => {
    expect(contextSourceLink('acme', { id: '1', documentName: 'x' })).toBeUndefined();
    expect(contextSourceLink('acme', { id: '1', documentName: 'x', binding: 'main', dataset: 'd 1', document: 'doc', chunkId: null })).toBe('/w/acme/context/datasets/d%201/documents/doc?binding=main');
  });
});
