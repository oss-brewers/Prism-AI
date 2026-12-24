/**
 * The browser's side of a passkey (FR-ID-005): the server sends the options of a WebAuthn ceremony as JSON
 * (`PublicKeyCredentialCreationOptionsJSON` or `…RequestOptionsJSON`, binary values in base64url), the browser's
 * `navigator.credentials` makes or uses the credential, and its answer goes back as JSON. Browsers that parse and
 * serialise the JSON themselves (`PublicKeyCredential.parseCreationOptionsFromJSON`, `toJSON`) do it; for the others
 * the conversions are done here.
 */

type Json = Record<string, unknown>;

/** Whether this browser can use passkeys at all. */
export function passkeysSupported(): boolean {
  return (
    typeof window !== 'undefined' && typeof window.PublicKeyCredential === 'function' && 'credentials' in navigator
  );
}

export function fromBase64Url(text: string): ArrayBuffer {
  const padded = text
    .replace(/-/g, '+')
    .replace(/_/g, '/')
    .padEnd(Math.ceil(text.length / 4) * 4, '=');
  const binary = atob(padded);
  const bytes = new Uint8Array(binary.length);
  for (let index = 0; index < binary.length; index++) {
    bytes[index] = binary.charCodeAt(index);
  }

  return bytes.buffer;
}

export function toBase64Url(data: ArrayBuffer | ArrayBufferView): string {
  const bytes =
    data instanceof ArrayBuffer ? new Uint8Array(data) : new Uint8Array(data.buffer, data.byteOffset, data.byteLength);
  let binary = '';
  for (const byte of bytes) {
    binary += String.fromCharCode(byte);
  }

  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

function descriptors(list: unknown): PublicKeyCredentialDescriptor[] | undefined {
  return Array.isArray(list)
    ? (list as Json[]).map((entry) => ({
        ...(entry as unknown as PublicKeyCredentialDescriptor),
        id: fromBase64Url(entry.id as string),
      }))
    : undefined;
}

/** The creation options of the JSON form, with their binary values as buffers. */
export function creationOptions(json: Json): PublicKeyCredentialCreationOptions {
  const user = json.user as Json;
  const excluded = descriptors(json.excludeCredentials);
  return {
    ...(json as unknown as PublicKeyCredentialCreationOptions),
    challenge: fromBase64Url(json.challenge as string),
    user: { ...(user as unknown as PublicKeyCredentialUserEntity), id: fromBase64Url(user.id as string) },
    ...(excluded ? { excludeCredentials: excluded } : {}),
  };
}

/** The request options of the JSON form, with their binary values as buffers. */
export function requestOptions(json: Json): PublicKeyCredentialRequestOptions {
  const allowed = descriptors(json.allowCredentials);
  return {
    ...(json as unknown as PublicKeyCredentialRequestOptions),
    challenge: fromBase64Url(json.challenge as string),
    ...(allowed ? { allowCredentials: allowed } : {}),
  };
}

/** A credential as JSON, as `PublicKeyCredential.toJSON()` writes it. */
export function credentialJson(credential: PublicKeyCredential): Json {
  const withJson = credential as PublicKeyCredential & { toJSON?: () => Json };
  if (typeof withJson.toJSON === 'function') {
    return withJson.toJSON() as unknown as Json;
  }

  const response = credential.response;
  const answer: Json = { clientDataJSON: toBase64Url(response.clientDataJSON) };
  if ('attestationObject' in response) {
    const attestation = response as AuthenticatorAttestationResponse;
    answer.attestationObject = toBase64Url(attestation.attestationObject);
    answer.transports = typeof attestation.getTransports === 'function' ? attestation.getTransports() : [];
  } else {
    const assertion = response as AuthenticatorAssertionResponse;
    answer.authenticatorData = toBase64Url(assertion.authenticatorData);
    answer.signature = toBase64Url(assertion.signature);
    if (assertion.userHandle) {
      answer.userHandle = toBase64Url(assertion.userHandle);
    }
  }

  return {
    id: credential.id,
    rawId: toBase64Url(credential.rawId),
    type: credential.type,
    authenticatorAttachment: credential.authenticatorAttachment ?? undefined,
    clientExtensionResults: credential.getClientExtensionResults(),
    response: answer,
  };
}

/** Makes a passkey with the server's creation options; the answer is the credential as JSON. */
export async function createPasskey(options: Json): Promise<Json> {
  const credential = (await navigator.credentials.create({
    publicKey: creationOptions(options),
  })) as PublicKeyCredential | null;
  if (!credential) {
    throw new Error('passkey.cancelled');
  }

  return credentialJson(credential);
}

/** Uses a passkey with the server's request options; the answer is the assertion as JSON. */
export async function assertPasskey(options: Json): Promise<Json> {
  const credential = (await navigator.credentials.get({
    publicKey: requestOptions(options),
  })) as PublicKeyCredential | null;
  if (!credential) {
    throw new Error('passkey.cancelled');
  }

  return credentialJson(credential);
}
