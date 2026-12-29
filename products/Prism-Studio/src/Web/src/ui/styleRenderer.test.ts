// The page's nonce reaches the style engine (L10, section 12): read from the meta element csp-nonce the host fills, never the build's placeholder,
// and given to every style element the renderer inserts.
import { afterEach, describe, expect, it } from 'vitest';
import { cspNonce, studioRenderer } from './styleRenderer';

function meta(content: string): void {
  const element = document.createElement('meta');
  element.name = 'csp-nonce';
  element.content = content;
  document.head.append(element);
}

afterEach(() => {
  document.head.querySelectorAll('meta[name="csp-nonce"]').forEach((m) => m.remove());
});

describe('styleRenderer', () => {
  it('reads the nonce the host wrote, and none from the placeholder or a page without one', () => {
    expect(cspNonce()).toBeUndefined();
    meta('__CSP_NONCE__');
    expect(cspNonce()).toBeUndefined();
    document.head.querySelector('meta[name="csp-nonce"]')?.remove();
    meta('r4nd0m+n0nce==');
    expect(cspNonce()).toBe('r4nd0m+n0nce==');
  });

  it('gives the nonce to the style elements it inserts, and nothing without one', () => {
    meta('r4nd0m+n0nce==');
    expect(studioRenderer().styleElementAttributes).toEqual({ nonce: 'r4nd0m+n0nce==' });
    document.head.querySelector('meta[name="csp-nonce"]')?.remove();
    expect(studioRenderer().styleElementAttributes ?? {}).toEqual({});
  });
});
