// Passkeys (L08, section 1.1; design 12, section 6.1): the browser's WebAuthn calls, with the server's options and the browser's answers
// carried as JSON, binary fields in base64url. Studio checks the answers; the client only converts them.
import type { PasskeyOptions } from '@/api/pending';

export function passkeysSupported(): boolean {
  return typeof window !== 'undefined' && typeof window.PublicKeyCredential === 'function' && typeof navigator.credentials?.get === 'function';
}

export function fromBase64Url(text: string): ArrayBuffer {
  const base64 = text.replace(/-/g, '+').replace(/_/g, '/').padEnd(Math.ceil(text.length / 4) * 4, '=');
  const binary = atob(base64);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i += 1) bytes[i] = binary.charCodeAt(i);
  return bytes.buffer;
}

export function toBase64Url(buffer: ArrayBuffer | ArrayBufferView): string {
  const bytes = buffer instanceof ArrayBuffer ? new Uint8Array(buffer) : new Uint8Array(buffer.buffer, buffer.byteOffset, buffer.byteLength);
  let binary = '';
  for (const b of bytes) binary += String.fromCharCode(b);
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

type Descriptor = { id: string; type?: string; transports?: string[] };

function descriptors(list: unknown): PublicKeyCredentialDescriptor[] {
  return (Array.isArray(list) ? (list as Descriptor[]) : []).map((d) => ({
    id: fromBase64Url(d.id), type: 'public-key', ...(d.transports ? { transports: d.transports as AuthenticatorTransport[] } : {}),
  }));
}

// The JSON form of WebAuthn (RegistrationResponseJSON, AuthenticationResponseJSON): the host's passkey handler requires clientExtensionResults
// and reads the authenticator's attachment and transports, which a real browser gives through methods, not fields (found by PasskeyJourney
// against the host with Chromium's virtual authenticator).
export function credentialJson(credential: PublicKeyCredential): Record<string, unknown> {
  const response = credential.response as AuthenticatorAssertionResponse & AuthenticatorAttestationResponse;
  const out: Record<string, unknown> = { clientDataJSON: toBase64Url(response.clientDataJSON) };
  if ('authenticatorData' in response && response.authenticatorData) out.authenticatorData = toBase64Url(response.authenticatorData);
  if ('signature' in response && response.signature) out.signature = toBase64Url(response.signature);
  if ('userHandle' in response && response.userHandle) out.userHandle = toBase64Url(response.userHandle);
  if ('attestationObject' in response && response.attestationObject) {
    out.attestationObject = toBase64Url(response.attestationObject);
    out.transports = typeof response.getTransports === 'function' ? response.getTransports() : [];
  }
  const extensions = typeof credential.getClientExtensionResults === 'function' ? credential.getClientExtensionResults() : {};
  return {
    id: credential.id, rawId: toBase64Url(credential.rawId), type: credential.type,
    ...(credential.authenticatorAttachment ? { authenticatorAttachment: credential.authenticatorAttachment } : {}),
    clientExtensionResults: extensions, response: out,
  };
}

/** Signs in or confirms with a passkey: the server's request options in, the assertion out. */
export async function getAssertion(options: PasskeyOptions, signal?: AbortSignal): Promise<Record<string, unknown>> {
  const { challenge, allowCredentials, ...rest } = options;
  const credential = await navigator.credentials.get({
    publicKey: { ...(rest as Omit<PublicKeyCredentialRequestOptions, 'challenge'>), challenge: fromBase64Url(challenge), allowCredentials: descriptors(allowCredentials) },
    ...(signal ? { signal } : {}),
  });
  if (!(credential instanceof PublicKeyCredential)) throw new DOMException('No passkey was chosen.', 'NotAllowedError');
  return credentialJson(credential);
}

/** Makes a passkey: the server's creation options in, the attestation out. */
export async function createAttestation(options: PasskeyOptions, signal?: AbortSignal): Promise<Record<string, unknown>> {
  const { challenge, user, excludeCredentials, ...rest } = options as PasskeyOptions & { user: { id: string; name: string; displayName: string }; excludeCredentials?: unknown };
  const credential = await navigator.credentials.create({
    publicKey: {
      ...(rest as Omit<PublicKeyCredentialCreationOptions, 'challenge' | 'user'>),
      challenge: fromBase64Url(challenge),
      user: { ...user, id: fromBase64Url(user.id) },
      excludeCredentials: descriptors(excludeCredentials),
    },
    ...(signal ? { signal } : {}),
  });
  if (!(credential instanceof PublicKeyCredential)) throw new DOMException('No passkey was made.', 'NotAllowedError');
  return credentialJson(credential);
}

/** The person closed the browser's passkey prompt: not an error to report. */
export function wasDismissed(error: unknown): boolean {
  return error instanceof DOMException && (error.name === 'NotAllowedError' || error.name === 'AbortError');
}
