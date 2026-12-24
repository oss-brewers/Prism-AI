import axe from 'axe-core';

/**
 * Runs the automated accessibility rules over rendered markup and returns one line per violation, so that a
 * failing assertion says what is wrong. An empty array means no rule was violated.
 *
 * Colour contrast is left to the browser-based audit: the test DOM does not compute colours.
 */
export async function findAccessibilityViolations(container: Element): Promise<string[]> {
  const results = await axe.run(container, { rules: { 'color-contrast': { enabled: false } } });
  return results.violations.map((violation) => `${violation.id}: ${violation.help}`);
}
