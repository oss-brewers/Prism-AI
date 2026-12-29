// PasskeyJourney (T13.3's open item; L10, section 16; L08, section 1.1): a real authenticator against the host's own passkey ceremonies. Chromium's
// virtual authenticator (the DevTools protocol's WebAuthn domain: CTAP2, built in, resident keys, user verification) stands where a person's
// platform authenticator would; the host checks its attestation and assertions with ASP.NET Core Identity's passkey handler, as it would a real
// device's. The person signs in with a password, makes a passkey on the account page, signs out, and signs in with the passkey twice: discoverable,
// with no address, and for the address typed. The passkey is removed at the end, so the account signs in with its password alone again.
//
// Run by the project "host" (STUDIO_E2E_HOST) against a host in multi-tenant mode whose identity module takes a fixed bootstrap code
// (Prism:Studio:Identity:BootstrapCode), given here as STUDIO_E2E_BOOTSTRAP_CODE: on a fresh database the journey makes its account with it;
// afterwards the code is spent and the account exists. L10, section 16, gives the commands.
import { expect, test, type CDPSession, type Page } from '@playwright/test';

const email = process.env.STUDIO_E2E_PASSKEY_EMAIL ?? 'passkey.journey@example.test';
const password = process.env.STUDIO_E2E_PASSKEY_PASSWORD ?? 'Passkey-journey-2026!';
const name = 'Passkey Journey';

type Credential = { credentialId: string; isResidentCredential: boolean; rpId?: string; userHandle?: string; signCount: number };

async function credentials(cdp: CDPSession, authenticatorId: string): Promise<Credential[]> {
  return ((await cdp.send('WebAuthn.getCredentials', { authenticatorId })) as { credentials: Credential[] }).credentials;
}

/** The account, made with the bootstrap code on a fresh database; a spent code means it was made by an earlier run. */
async function ensureAccount(page: Page, code: string): Promise<void> {
  const status = await page.evaluate(async ({ code, email, password, name }) => {
    await fetch('/api/v1/auth/options');
    const token = decodeURIComponent(document.cookie.split('; ').find((c) => c.startsWith('prism-studio-csrf='))?.split('=')[1] ?? '');
    const response = await fetch('/api/v1/auth/bootstrap', {
      method: 'POST', headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': token },
      body: JSON.stringify({ code, email, password, displayName: name }),
    });
    return response.status;
  }, { code, email, password, name });
  expect([201, 401, 409]).toContain(status);
}

/** Signed out from the account menu of the account page (a person in no workspace yet sees the workspace chooser, which has no shell). */
async function signOut(page: Page): Promise<void> {
  await page.goto('/me');
  await page.getByRole('button', { name: `Account of ${name}` }).click();
  await page.getByRole('menuitem', { name: 'Sign out' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in to Prism AI Studio' })).toBeVisible();
}

/** Signed in: the client leaves the sign-in page for the person's workspaces, and the host knows the session's account. */
async function expectSignedIn(page: Page): Promise<void> {
  await expect(page.getByRole('heading', { level: 1, name: 'Your workspaces' })).toBeVisible({ timeout: 15_000 });
  const me = await page.evaluate(async () => { const r = await fetch('/api/v1/me'); return { status: r.status, body: r.ok ? await r.json() as { email: string } : null }; });
  expect(me.status).toBe(200);
  expect(me.body?.email).toBe(email);
}

test('a passkey made with a real authenticator registers and signs in against the host', async ({ page }, info) => {
  test.skip(info.project.name !== 'host', 'the ceremonies are the host\'s: run with STUDIO_E2E_HOST');
  const code = process.env.STUDIO_E2E_BOOTSTRAP_CODE;
  test.skip(!code, 'the journey makes its account with the host\'s bootstrap code: set STUDIO_E2E_BOOTSTRAP_CODE');
  test.setTimeout(120_000);

  // A built-in authenticator that keeps discoverable credentials and verifies its user, answering every ceremony at once.
  const cdp = await page.context().newCDPSession(page);
  await cdp.send('WebAuthn.enable');
  const { authenticatorId } = await cdp.send('WebAuthn.addVirtualAuthenticator', {
    options: { protocol: 'ctap2', transport: 'internal', hasResidentKey: true, hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true },
  });

  await page.goto('/sign-in');
  await ensureAccount(page, code!);

  // Signed in with the password: the account has no second factor yet.
  const form = page.getByRole('form', { name: 'Sign in to Prism AI Studio' });
  await form.getByRole('textbox', { name: /^Email/ }).fill(email);
  await form.getByLabel(/^Password/).fill(password);
  await form.getByRole('button', { name: 'Sign in' }).click();
  await expectSignedIn(page);

  // The passkey, made on the account page: the host's creation options, the authenticator's attestation, the host's check.
  await page.goto('/me');
  await page.getByRole('button', { name: 'Add a passkey' }).click();
  const naming = page.getByRole('dialog', { name: 'Add a passkey' });
  await naming.getByRole('textbox', { name: /^Name/ }).fill('Virtual authenticator');
  await naming.getByRole('button', { name: 'Make passkey' }).click();
  // The account's first second factor: the host answers with its recovery codes, which the client shows once.
  const codes = page.getByRole('alertdialog', { name: 'Your recovery codes' });
  await expect(codes).toBeVisible();
  await expect(codes.getByLabel('Value')).toHaveValue(/\S+/);
  await codes.getByRole('checkbox', { name: 'I have copied it' }).check();
  await codes.getByRole('button', { name: 'Close' }).click();
  await expect(page.getByRole('row', { name: /Virtual authenticator/ })).toBeVisible();

  const made = await credentials(cdp, authenticatorId);
  expect(made).toHaveLength(1);
  expect(made[0]!.isResidentCredential).toBe(true);
  expect(made[0]!.rpId).toBe(new URL(page.url()).hostname);

  // Signed in with the passkey alone, no address typed: the discoverable credential names its account.
  await signOut(page);
  await page.getByRole('button', { name: 'Sign in with a passkey' }).click();
  await expectSignedIn(page);

  // And for the address typed: the host offers that account's passkeys.
  await signOut(page);
  await page.getByRole('form', { name: 'Sign in to Prism AI Studio' }).getByRole('textbox', { name: /^Email/ }).fill(email);
  await page.getByRole('button', { name: 'Sign in with a passkey' }).click();
  await expectSignedIn(page);

  // Each assertion was the authenticator's, counted by it.
  const used = await credentials(cdp, authenticatorId);
  expect(used[0]!.signCount).toBeGreaterThanOrEqual(made[0]!.signCount + 2);

  // The passkey removed again, so that the next run signs in with the password alone.
  await page.goto('/me');
  await page.getByRole('button', { name: 'Actions for Virtual authenticator' }).click();
  await page.getByRole('menuitem', { name: 'Remove passkey' }).click();
  await page.getByRole('alertdialog', { name: /Remove the passkey/ }).getByRole('button', { name: 'Remove passkey' }).click();
  await expect(page.getByText('No passkeys yet')).toBeVisible();
});
