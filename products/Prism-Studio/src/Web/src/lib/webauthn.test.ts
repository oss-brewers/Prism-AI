// The JSON form of a browser's credential (WebAuthn's RegistrationResponseJSON and AuthenticationResponseJSON), as the host's passkey handler
// reads it. A real browser gives the extension results, the attachment and the transports through methods and getters; leaving them out made
// the host refuse every real authenticator's attestation (PasskeyJourney, e2e/passkey.spec.ts).
import { describe, expect, it } from 'vitest';
import { credentialJson, fromBase64Url, toBase64Url } from './webauthn';

const bytes = (...values: number[]) => new Uint8Array(values).buffer;

function credential(response: Record<string, unknown>, attachment: string | null = 'platform'): PublicKeyCredential {
  return {
    id: 'AQID', type: 'public-key', rawId: bytes(1, 2, 3), authenticatorAttachment: attachment, response,
    getClientExtensionResults: () => ({ credProps: { rk: true } }),
  } as unknown as PublicKeyCredential;
}

describe('credentialJson', () => {
  it('carries an attestation with its transports, the attachment and the extension results', () => {
    const json = credentialJson(credential({ clientDataJSON: bytes(10), attestationObject: bytes(40, 41), getTransports: () => ['internal', 'hybrid'] }));
    expect(json).toEqual({
      id: 'AQID', rawId: 'AQID', type: 'public-key', authenticatorAttachment: 'platform', clientExtensionResults: { credProps: { rk: true } },
      response: { clientDataJSON: 'Cg', attestationObject: 'KCk', transports: ['internal', 'hybrid'] },
    });
  });

  it('carries an assertion with its user handle, and no attachment the browser did not report', () => {
    const json = credentialJson(credential({ clientDataJSON: bytes(10), authenticatorData: bytes(20), signature: bytes(30), userHandle: bytes(7) }, null));
    expect(json).not.toHaveProperty('authenticatorAttachment');
    expect(json.clientExtensionResults).toEqual({ credProps: { rk: true } });
    expect(json.response).toEqual({ clientDataJSON: 'Cg', authenticatorData: 'FA', signature: 'Hg', userHandle: 'Bw' });
  });

  it('round-trips base64url without padding', () => {
    const value = bytes(251, 255, 0, 1);
    expect(toBase64Url(value)).toBe('-_8AAQ');
    expect(new Uint8Array(fromBase64Url('-_8AAQ'))).toEqual(new Uint8Array(value));
  });
});
