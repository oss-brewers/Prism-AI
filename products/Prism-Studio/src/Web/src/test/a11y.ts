// The automated accessibility check of the component tier (design 12, sections 9 and 12): axe-core, judged by vitest-axe's matcher.
// Contrast is checked in the browser tier, since jsdom computes no colours; a component tested alone is not inside the page's landmarks.
import axe from 'axe-core';
import { expect } from 'vitest';

const options: axe.RunOptions = {
  rules: {
    'color-contrast': { enabled: false },
    region: { enabled: false },
  },
};

export async function expectAccessible(element: Element = document.body): Promise<void> {
  const results = await axe.run(element, options);
  expect(results).toHaveNoViolations();
}
