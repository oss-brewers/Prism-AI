import { describe, expect, it } from 'vitest';

import { creationOptions, credentialJson, fromBase64Url, requestOptions, toBase64Url } from './webauthn';

function bytes(buffer: ArrayBuffer | BufferSource | undefined): number[] {
  return [...new Uint8Array(buffer as ArrayBuffer)];
}

describe('WebAuthnTests', () => {
  it('round-trips base64url without padding', () => {
    const data = new Uint8Array([0, 1, 2, 250, 251, 252, 253, 254, 255]);

    const text = toBase64Url(data);

    expect(text).toBe('AAEC-vv8_f7_');
    expect(bytes(fromBase64Url(text))).toEqual([...data]);
  });

  it('turns the creation options of the JSON form into buffers', () => {
    const options = creationOptions({
      rp: { id: 'localhost', name: 'localhost' },
      user: { id: toBase64Url(new Uint8Array([7, 8])), name: 'priya@example.com', displayName: 'Priya' },
      challenge: toBase64Url(new Uint8Array([1, 2, 3])),
      pubKeyCredParams: [{ type: 'public-key', alg: -7 }],
      excludeCredentials: [{ type: 'public-key', id: toBase64Url(new Uint8Array([9])), transports: ['internal'] }],
    });

    expect(bytes(options.challenge)).toEqual([1, 2, 3]);
    expect(bytes(options.user.id)).toEqual([7, 8]);
    expect(options.user.name).toBe('priya@example.com');
    expect(bytes(options.excludeCredentials?.[0]?.id)).toEqual([9]);
    expect(options.excludeCredentials?.[0]?.transports).toEqual(['internal']);
  });

  it('turns the request options of the JSON form into buffers', () => {
    const options = requestOptions({
      challenge: toBase64Url(new Uint8Array([4, 5])),
      rpId: 'localhost',
      allowCredentials: [{ type: 'public-key', id: toBase64Url(new Uint8Array([6])) }],
    });

    expect(bytes(options.challenge)).toEqual([4, 5]);
    expect(options.rpId).toBe('localhost');
    expect(bytes(options.allowCredentials?.[0]?.id)).toEqual([6]);
  });

  it('writes an assertion as JSON when the browser cannot', () => {
    const credential = {
      id: 'Bg',
      rawId: new Uint8Array([6]).buffer,
      type: 'public-key',
      authenticatorAttachment: 'platform',
      getClientExtensionResults: () => ({}),
      response: {
        clientDataJSON: new Uint8Array([1]).buffer,
        authenticatorData: new Uint8Array([2]).buffer,
        signature: new Uint8Array([3]).buffer,
        userHandle: new Uint8Array([4]).buffer,
      },
    } as unknown as PublicKeyCredential;

    expect(credentialJson(credential)).toEqual({
      id: 'Bg',
      rawId: 'Bg',
      type: 'public-key',
      authenticatorAttachment: 'platform',
      clientExtensionResults: {},
      response: { clientDataJSON: 'AQ', authenticatorData: 'Ag', signature: 'Aw', userHandle: 'BA' },
    });
  });
});
