// The style engine's renderer for the page (L10, section 12): the host's content security policy allows a style element only with the nonce it
// wrote into the page's meta element csp-nonce, fresh for each page, so every style element Griffel and Fluent's theme insert carries it. Without a
// nonce (development, tests, a page the host did not serve) the renderer is Griffel's own.
import { createDOMRenderer, type GriffelRenderer } from '@fluentui/react-components';

export { RendererProvider } from '@fluentui/react-components';

/** The nonce the host wrote into the page; undefined when the page holds none, or still holds the build's placeholder. */
export function cspNonce(doc: Document = document): string | undefined {
  const value = doc.querySelector<HTMLMetaElement>('meta[name="csp-nonce"]')?.content;
  return value !== undefined && value.length > 0 && !value.startsWith('__') ? value : undefined;
}

/** The renderer every style of the page goes through, carrying the page's nonce where it has one. */
export function studioRenderer(doc: Document = document): GriffelRenderer {
  const nonce = cspNonce(doc);
  return createDOMRenderer(doc, nonce === undefined ? undefined : { styleElementAttributes: { nonce } });
}
