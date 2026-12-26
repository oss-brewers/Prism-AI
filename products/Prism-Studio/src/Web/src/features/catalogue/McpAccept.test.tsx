// An MCP server's changed tools (design 12, section 6.9): Refresh shows the difference with each tool's risk; Accept takes it.
import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';

describe('McpAccept', () => {
  it('shows the difference after a refresh and accepts it', async () => {
    const { user } = renderApp('/w/default/catalogue/mcp');
    const server = await screen.findByRole('region', { name: 'CRM' });
    expect(within(server).getByRole('list', { name: 'Tools of CRM' })).toHaveTextContent('update-address');
    await user.click(within(server).getByRole('button', { name: 'Refresh' }));
    const difference = await within(server).findByRole('region', { name: 'What changed since the tools were accepted' });
    expect(difference).toHaveTextContent('New: merge-customers');
    expect(difference).toHaveTextContent('Destructive');
    expect(difference).toHaveTextContent('Changed: find-customer');
    expect(difference).toHaveTextContent('Gone: update-address');
    await user.click(within(difference).getByRole('button', { name: 'Accept' }));
    await waitFor(() => expect(within(server).queryByRole('region', { name: 'What changed since the tools were accepted' })).not.toBeInTheDocument());
    const tools = within(server).getByRole('list', { name: 'Tools of CRM' });
    expect(tools).toHaveTextContent('merge-customers');
    expect(tools).not.toHaveTextContent('update-address');
    expect(db.find('mcp-servers', 'crm')!.pending).toBeUndefined();
  });
});
