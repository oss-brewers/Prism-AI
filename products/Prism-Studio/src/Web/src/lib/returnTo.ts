// The return address kept through sign-in (design 12, section 6.1): only a path of this site, never another origin, never sign-in itself.
export function safeReturn(value: string | null | undefined, fallback = '/'): string {
  if (!value || !value.startsWith('/') || value.startsWith('//') || value.startsWith('/\\')) return fallback;
  if (value === '/sign-in' || value.startsWith('/sign-in?') || value.startsWith('/sign-in/')) return fallback;
  return value;
}
