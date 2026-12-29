// ContentPolicyJourney (T13.1's open item, closed by T12.5; L10, section 12): against the host's own build and its Content-Security-Policy
// (style-src 'self', no inline script), the client starts, Fluent UI inserts its styles at run time, the first page renders styled,
// and the browser reports no violation of the policy. Run by the project "host" (STUDIO_E2E_HOST); the mock server sends no policy.
import { expect, test } from '@playwright/test';

test('the host\'s content policy holds while the client and its run-time styles render', async ({ page }, info) => {
  test.skip(info.project.name !== 'host', 'the policy is the host\'s: run with STUDIO_E2E_HOST');
  const violations: string[] = [];
  page.on('console', (message) => { if (/Content Security Policy|Refused to (apply|load|execute)/i.test(message.text())) violations.push(message.text()); });
  await page.addInitScript(() => {
    (window as unknown as { violations: string[] }).violations = [];
    document.addEventListener('securitypolicyviolation', (event) => {
      (window as unknown as { violations: string[] }).violations.push(`${event.violatedDirective} ${event.blockedURI}`);
    });
  });

  const response = await page.goto('/');
  const policy = response?.headers()['content-security-policy'] ?? '';
  expect(policy).toContain("style-src 'self'");
  expect(policy).toContain("script-src 'self'");

  // Signed out, the host shows its sign-in page, or over plain HTTP in Production the notice that sign-in needs HTTPS: either way Fluent's
  // controls, styled by the rules it inserted at run time, which a policy that blocked them would leave bare.
  const control = page.getByRole('button').first();
  await expect(control).toBeVisible();
  const styled = await control.evaluate((element) => {
    const style = getComputedStyle(element);
    return { radius: style.borderTopLeftRadius, padding: style.paddingLeft, sheets: document.styleSheets.length, styles: document.querySelectorAll('style').length };
  });
  const reported = await page.evaluate(() => (window as unknown as { violations: string[] }).violations);
  info.annotations.push({ type: 'styled', description: JSON.stringify(styled) }, { type: 'violations', description: JSON.stringify([...reported, ...violations].slice(0, 5)) });

  expect([...reported, ...violations]).toEqual([]);
  expect(styled.sheets).toBeGreaterThan(0);
  expect(styled.radius).not.toBe('0px');
});
