// A browser with passkeys, for tests: PublicKeyCredential and navigator.credentials answering as an authenticator would.
import { vi } from 'vitest';

class FakeCredential {
  readonly id = 'cred-1';
  readonly type = 'public-key';
  readonly rawId = new Uint8Array([1, 2, 3]).buffer;
  constructor(readonly response: Record<string, ArrayBuffer>) {}
}

export function installPasskeys(): { get: ReturnType<typeof vi.fn>; create: ReturnType<typeof vi.fn> } {
  const bytes = (n: number) => new Uint8Array([n, n + 1, n + 2]).buffer;
  const get = vi.fn(() => Promise.resolve(new FakeCredential({ clientDataJSON: bytes(10), authenticatorData: bytes(20), signature: bytes(30) })));
  const create = vi.fn(() => Promise.resolve(new FakeCredential({ clientDataJSON: bytes(10), attestationObject: bytes(40) })));
  Object.defineProperty(window, 'PublicKeyCredential', { configurable: true, value: FakeCredential });
  Object.defineProperty(navigator, 'credentials', { configurable: true, value: { get, create } });
  return { get, create };
}

export function removePasskeys(): void {
  Reflect.deleteProperty(window, 'PublicKeyCredential');
  Reflect.deleteProperty(navigator, 'credentials');
}
