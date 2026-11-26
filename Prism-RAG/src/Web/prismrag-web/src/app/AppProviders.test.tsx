import { makeStyles } from '@fluentui/react-components';
import { render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';

import { AppProviders, createStyleRenderer } from './AppProviders';

const useStyles = makeStyles({ marked: { color: 'rgb(1, 2, 3)' } });

function Styled() {
  return <p className={useStyles().marked}>styled</p>;
}

function placeNonce(content: string) {
  const meta = document.createElement('meta');
  meta.name = 'csp-nonce';
  meta.content = content;
  document.head.append(meta);
}

afterEach(() => {
  document.head.querySelectorAll('meta[name="csp-nonce"], style').forEach((element) => {
    element.remove();
  });
});

describe('StyleNonceTests', () => {
  it('puts the nonce of the entry page on every style element', async () => {
    placeNonce('r4nd0m-n0nce');

    render(
      <AppProviders>
        <Styled />
      </AppProviders>,
    );

    expect(await screen.findByText('styled')).toBeInTheDocument();
    const styles = [...document.head.querySelectorAll('style')];
    expect(styles.length).toBeGreaterThan(0);
    expect(styles.map((style) => style.getAttribute('nonce'))).toEqual(styles.map(() => 'r4nd0m-n0nce'));
  });

  it('puts no nonce on the styles when the page did not come from the API host', () => {
    placeNonce('__CSP_NONCE__');
    const renderer = createStyleRenderer();

    renderer.insertCSSRules({ d: ['.x{color:red;}'] });

    expect([...document.head.querySelectorAll('style')].some((style) => style.hasAttribute('nonce'))).toBe(false);
  });
});
