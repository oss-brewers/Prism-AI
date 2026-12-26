// Sandboxes (design 12, section 6.9): within or outside the policy with the rule; the try pane runs code where the deployment can, and is
// absent where it cannot.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';

describe('SandboxTry', () => {
  it('runs code in a profile within the policy and names the rule of one outside it', async () => {
    const { user } = renderApp('/w/default/catalogue/sandboxes');
    const standard = await screen.findByRole('region', { name: 'standard' });
    expect(standard).toHaveTextContent('Within policy');
    const networked = screen.getByRole('region', { name: 'networked' });
    expect(networked).toHaveTextContent('Outside policy');
    expect(networked).toHaveTextContent('No outbound network from sandboxes');
    const pane = await within(standard).findByRole('region', { name: 'Try it' });
    expect(within(networked).queryByRole('region', { name: 'Try it' })).not.toBeInTheDocument();
    await user.click(within(pane).getByRole('button', { name: 'Run' }));
    expect(await within(pane).findByLabelText('Output')).toHaveTextContent('ran 14 characters');
    expect(pane).toHaveTextContent('Exit code 0');
  });

  it('is absent where the deployment has no sandbox', async () => {
    server.use(http.get(/\/catalog\/capabilities$/, () => HttpResponse.json({ context: true, sandbox: false, bindings: [] })));
    renderApp('/w/default/catalogue/sandboxes');
    const standard = await screen.findByRole('region', { name: 'standard' });
    await waitFor(() => expect(standard).toHaveTextContent('Within policy'));
    await new Promise((r) => setTimeout(r, 100));
    expect(within(standard).queryByRole('region', { name: 'Try it' })).not.toBeInTheDocument();
  });
});
