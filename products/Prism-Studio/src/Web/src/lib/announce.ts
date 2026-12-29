// The live regions (design 12, section 9; L10, section 7): what a drag moved, what a shortcut did, a save's outcome. One polite and one
// assertive region, created on first use, visually hidden. A message is cleared and written again on the next frame so that saying the same
// thing twice is still heard.

const regions: Partial<Record<'polite' | 'assertive', HTMLElement>> = {};

export const liveRegionId = { polite: 'studio-live-polite', assertive: 'studio-live-assertive' } as const;

function region(politeness: 'polite' | 'assertive'): HTMLElement {
  const existing = regions[politeness];
  if (existing?.isConnected) return existing;
  const element = document.createElement('div');
  element.id = liveRegionId[politeness];
  element.setAttribute('aria-live', politeness);
  element.setAttribute('aria-atomic', 'true');
  element.setAttribute('role', politeness === 'assertive' ? 'alert' : 'status');
  Object.assign(element.style, {
    position: 'absolute', width: '1px', height: '1px', margin: '-1px', padding: '0', overflow: 'hidden',
    clip: 'rect(0 0 0 0)', whiteSpace: 'nowrap', border: '0',
  });
  document.body.appendChild(element);
  regions[politeness] = element;
  return element;
}

export function announce(message: string, politeness: 'polite' | 'assertive' = 'polite'): void {
  const element = region(politeness);
  element.textContent = '';
  const write = () => {
    element.textContent = message;
  };
  if (typeof requestAnimationFrame === 'function') requestAnimationFrame(write);
  else write();
}

/** What the region says now; for tests. */
export function announced(politeness: 'polite' | 'assertive' = 'polite'): string {
  return regions[politeness]?.textContent ?? '';
}
