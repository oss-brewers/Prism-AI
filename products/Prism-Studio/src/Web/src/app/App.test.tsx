import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { mockCode, problem } from '@/mocks/handlers';
import { expectAccessible } from '@/test/a11y';
import { setViewport } from '@/test/media';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';
import { usePreferences } from '@/lib/preferences';

const nav = () => screen.getByRole('navigation', { name: 'Main navigation' });

describe('The shell', () => {
  it('goes from / to the last workspace, with the landmarks, the skip links and the page heading', async () => {
    usePreferences.getState().setLastWorkspace('default');
    const { router } = renderApp('/');
    expect(await screen.findByRole('heading', { level: 1, name: 'Home' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/w/default');
    expect(screen.getByRole('banner')).toBeInTheDocument();
    expect(screen.getByRole('main')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Skip to content' })).toHaveAttribute('href', '#main-content');
    expect(screen.getByRole('link', { name: 'Skip to navigation' })).toHaveAttribute('href', '#main-nav');
    await waitFor(() => expect(document.title).toBe('Home · Prism AI Studio'));
    await expectAccessible();
  });

  it('navigates every area by pointer, marking the current one', async () => {
    const { user, router } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    for (const [label, path, heading] of [
      ['Build', '/w/default/solutions', 'Build'], ['Apps', '/w/default/apps', 'Apps'], ['Inbox', '/w/default/inbox', 'Inbox'],
      ['Runs', '/w/default/runs', 'Runs'], ['Catalogue', '/w/default/catalogue', 'Catalogue'], ['Context', '/w/default/context', 'Context'],
      ['Operate', '/w/default/operate', 'Operate'], ['Settings', '/w/default/settings', 'Settings'], ['Admin', '/admin', 'Admin'],
      ['Home', '/w/default', 'Home'],
    ] as const) {
      await user.click(within(nav()).getByRole('link', { name: new RegExp(`^${label}`) }));
      expect(await screen.findByRole('heading', { level: 1, name: heading })).toBeInTheDocument();
      // An area may open on its first section (Settings on Members and groups).
      await waitFor(() => expect(router.state.location.pathname.startsWith(path)).toBe(true));
      expect(within(nav()).getByRole('link', { current: 'page' })).toHaveAccessibleName(new RegExp(`^${label}`));
    }
  });

  it('navigates by keyboard: the G shortcuts, and Tab through the rail', async () => {
    const { user, router } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('gb');
    expect(await screen.findByRole('heading', { level: 1, name: 'Build' })).toBeInTheDocument();
    await user.keyboard('gi');
    expect(await screen.findByRole('heading', { level: 1, name: 'Inbox' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/w/default/inbox');
    const home = within(nav()).getByRole('link', { name: 'Home' });
    home.focus();
    await user.keyboard('{Enter}');
    expect(await screen.findByRole('heading', { level: 1, name: 'Home' })).toBeInTheDocument();
  });

  it('shows the inbox count from the inbox', async () => {
    renderApp();
    await screen.findByRole('navigation', { name: 'Main navigation' });
    expect(await screen.findByRole('link', { name: 'Inbox: 4 items waiting' })).toBeInTheDocument();
  });

  it('leaves out what the person cannot use, and refuses its address with words', async () => {
    server.use(http.get(`${testOrigin}/api/v1/me`, () => HttpResponse.json({
      id: 'usr_v', name: 'Vic Viewer', email: 'v@example.test', mfa: { enrolled: false, methods: [] },
      workspaces: [{ id: 'w', slug: 'default', name: 'Customer care', role: 'viewer' }],
    })));
    renderApp('/w/default/settings');
    expect(await screen.findByText("You don't have access to this")).toBeInTheDocument();
    for (const absent of ['Build', 'Catalogue', 'Operate', 'Settings', 'Admin']) {
      expect(within(nav()).queryByRole('link', { name: absent })).not.toBeInTheDocument();
    }
    expect(within(nav()).getByRole('link', { name: 'Apps' })).toBeInTheDocument();
  });

  it('registers no Context area without the capability', async () => {
    server.use(http.get(`${testOrigin}/api/v1/workspaces/:ws/catalog/capabilities`, () => HttpResponse.json({ context: false, sandbox: true, bindings: [] })));
    renderApp('/w/default/context');
    expect(await screen.findByRole('heading', { name: "This page doesn't exist" })).toBeInTheDocument();
    await waitFor(() => expect(within(nav()).queryByRole('link', { name: 'Context' })).not.toBeInTheDocument());
  });

  it('sends a signed-out person to sign-in, returning to where they were', async () => {
    server.use(http.get(`${testOrigin}/api/v1/me`, () => problem('studio.auth.required', 'Sign in.')));
    const { router } = renderApp('/w/default/runs?state=failed');
    expect(await screen.findByRole('heading', { level: 1, name: 'Sign in to Prism AI Studio' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/sign-in');
    expect(router.state.location.search).toBe(`?return=${encodeURIComponent('/w/default/runs?state=failed')}`);
  });

  it('says in words when Studio cannot be reached, with Retry', async () => {
    server.use(http.get(`${testOrigin}/api/v1/me`, () => HttpResponse.error()));
    renderApp();
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent("Studio can't be reached. Check your connection.");
    expect(within(alert).getByRole('button', { name: 'Try again' })).toBeInTheDocument();
  });

  it('refuses a workspace the person is not in', async () => {
    renderApp('/w/elsewhere');
    expect(await screen.findByText("You don't have access to this workspace")).toBeInTheDocument();
  });

  it('says what a workspace that asks for a second factor needs, and opens it once one is set up in the account', async () => {
    const policy = db.find('policies', 'default')!;
    db.update('policies', 'default', { policy: { ...(policy.policy as object), access: { requireSecondFactor: true } } });
    db.update('me', 'usr_dana', { mfa: { enrolled: false, methods: [] } });
    const { user, router } = renderApp('/w/default/solutions');
    expect(await screen.findByRole('heading', { name: 'This workspace asks for a second factor' })).toBeInTheDocument();
    const main = screen.getByRole('main');
    expect(main).toHaveTextContent('Customer care lets its members in only when they have signed in with a second factor: an authenticator app, a passkey or a recovery code.');
    // Not the shell with every area failing, and not a generic error.
    expect(screen.queryByRole('navigation', { name: 'Main navigation' })).not.toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(within(main).getByRole('link', { name: 'Choose another workspace' })).toHaveAttribute('href', '/workspaces');
    await waitFor(() => expect(document.title).toBe('This workspace asks for a second factor · Prism AI Studio'));
    await expectAccessible(main);
    // Asking again without one changes nothing.
    await user.click(within(main).getByRole('button', { name: 'Try again' }));
    expect(await screen.findByRole('heading', { name: 'This workspace asks for a second factor' })).toBeInTheDocument();

    // The account is not the workspace's: a second factor is set up there, which marks the session.
    await user.click(within(main).getByRole('link', { name: 'Set up a second factor' }));
    expect(await screen.findByRole('heading', { level: 1, name: 'Account' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/me');
    await user.click(await screen.findByRole('button', { name: 'Set up' }));
    const dialog = await screen.findByRole('dialog', { name: 'Set up an authenticator app' });
    await user.type(within(dialog).getByRole('textbox', { name: /Code from the app/ }), mockCode);
    await user.click(within(dialog).getByRole('button', { name: 'Turn on' }));
    const codes = await screen.findByRole('alertdialog', { name: 'Your recovery codes' });
    await user.click(within(codes).getByRole('checkbox', { name: 'I have copied it' }));
    await user.click(within(codes).getByRole('button', { name: 'Close' }));
    await router.navigate('/w/default/solutions');
    expect(await screen.findByRole('heading', { level: 1, name: 'Build' })).toBeInTheDocument();
    expect(await screen.findByText('Support assistant')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'This workspace asks for a second factor' })).not.toBeInTheDocument();
  });

  it('sends a person whose session was opened without the second factor they have to sign in again', async () => {
    server.use(http.get(`${testOrigin}/api/v1/workspaces/:ws/catalog/capabilities`, () => problem('studio.workspace.second_factor_required', "The workspace's policy asks for a second factor.", 403)));
    const { user, router } = renderApp('/w/default/runs');
    expect(await screen.findByRole('heading', { name: 'This workspace asks for a second factor' })).toBeInTheDocument();
    expect(screen.getByRole('main')).toHaveTextContent('You have one, but this session was opened without it: sign in again and give it.');
    expect(screen.queryByRole('link', { name: 'Set up a second factor' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Sign in again' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/sign-in'));
    expect(router.state.location.search).toBe(`?return=${encodeURIComponent('/w/default/runs')}`);
  });

  it('shows the same screen when the workspace comes to ask for a second factor while the person works', async () => {
    const { router } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    const policy = db.find('policies', 'default')!;
    db.update('policies', 'default', { policy: { ...(policy.policy as object), access: { requireSecondFactor: true } } });
    db.update('me', 'usr_dana', { mfa: { enrolled: false, methods: [] } });
    // The next page's first read is refused; the guard then asks its own again and shows what the workspace asks.
    await router.navigate('/w/default/solutions');
    expect(await screen.findByRole('heading', { name: 'This workspace asks for a second factor' })).toBeInTheDocument();
  });

  it('switches workspace from the switcher, searching by name, and shows a workspace that is not active', async () => {
    const { user, router } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.click(screen.getByRole('button', { name: /Workspace: Customer care/ }));
    await user.type(await screen.findByRole('textbox', { name: 'Find a workspace' }), 'fin');
    const finance = await screen.findByRole('button', { name: /Finance operations/ });
    expect(within(finance).getByText('Provisioning')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Customer care/ })).not.toBeInTheDocument();
    await user.click(finance);
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/finance'));
    expect(await screen.findByText(/Finance operations is being set up/)).toBeInTheDocument();
  });

  it('reaches every workspace and creating one from the switcher, which offers creating only to a person who may', async () => {
    const { user, router } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.click(screen.getByRole('button', { name: /Workspace: Customer care/ }));
    await user.click(await screen.findByRole('button', { name: 'Create workspace' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/workspaces/new'));
    await user.click(await screen.findByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/workspaces'));
    await user.click(await screen.findByRole('link', { name: /Customer care/ }));
    await user.click(await screen.findByRole('button', { name: /Workspace: Customer care/ }));
    await user.click(await screen.findByRole('button', { name: 'All workspaces' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/workspaces'));
  });

  it('offers no Create workspace in the switcher to a person who may not create one', async () => {
    db.update('me', db.list('me')[0]!.id, { canCreateWorkspaces: false });
    const { user } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.click(screen.getByRole('button', { name: /Workspace: Customer care/ }));
    expect(await screen.findByRole('button', { name: 'All workspaces' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Create workspace' })).not.toBeInTheDocument();
  });

  it('shows a degraded component in a banner that can be dismissed', async () => {
    server.use(http.get(`${testOrigin}/api/v1/workspaces/:ws/system/health`, () => HttpResponse.json({
      status: 'degraded', components: [{ id: 'gateway', name: 'Prism Gateway', status: 'degraded' }, { id: 'agents', name: 'Prism-Agents', status: 'healthy' }],
    })));
    const { user } = renderApp();
    expect(await screen.findByText("Some parts of Studio aren't working: Prism Gateway")).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Dismiss' }));
    expect(screen.queryByText(/Some parts of Studio/)).not.toBeInTheDocument();
  });

  it('collapses the rail below 1280 px, keeps the person\'s choice, and is a drawer below 768 px', async () => {
    setViewport({ width: 1100 });
    const { user } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(within(nav()).queryByText('Apps')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Expand navigation' }));
    expect(within(nav()).getByText('Apps')).toBeInTheDocument();
    expect(usePreferences.getState().navExpanded).toBe(true);

    setViewport({ width: 600 });
    await waitFor(() => expect(screen.queryByRole('navigation', { name: 'Main navigation' })).not.toBeInTheDocument());
    await user.click(screen.getByRole('button', { name: 'Open navigation' }));
    const drawerNav = await screen.findByRole('navigation', { name: 'Main navigation' });
    await user.click(await within(drawerNav).findByRole('link', { name: /^Build/ }));
    expect(await screen.findByRole('heading', { name: 'This needs a wider screen' })).toBeInTheDocument();
  });

  it('renders in the light, dark and high-contrast themes, following the system', async () => {
    const { user } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(document.documentElement.dataset.theme).toBe('light');
    setViewport({ dark: true });
    await waitFor(() => expect(document.documentElement.dataset.theme).toBe('dark'));
    setViewport({ forcedColors: true });
    await waitFor(() => expect(document.documentElement.dataset.theme).toBe('high-contrast'));
    await user.click(screen.getByRole('button', { name: 'Account of Dana Ilić' }));
    await user.click(await screen.findByRole('menuitemradio', { name: 'light' }));
    await waitFor(() => expect(document.documentElement.dataset.theme).toBe('light'));
    expect(usePreferences.getState().theme).toBe('light');
    await expectAccessible();
  });

  it('lists the shortcuts that work here with ?', async () => {
    const { user } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('?');
    const dialog = await screen.findByRole('dialog', { name: 'Keyboard shortcuts' });
    expect(await within(dialog).findByRole('row', { name: /Go to Build G then B/ })).toBeInTheDocument();
    expect(await within(dialog).findByRole('row', { name: /Open the command palette Ctrl K/ })).toBeInTheDocument();
    await expectAccessible(dialog);
  });

  it('answers an unknown page inside the shell', async () => {
    renderApp('/w/default/nowhere');
    expect(await screen.findByRole('heading', { name: "This page doesn't exist" })).toBeInTheDocument();
    expect(nav()).toBeInTheDocument();
  });
});
