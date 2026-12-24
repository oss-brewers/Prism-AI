import { useSyncExternalStore, type AnchorHTMLAttributes, type MouseEvent } from 'react';

// A small router over the History API, as Prism Gateway's console has. Paths inside the console are written without the base (/console by
// default), which Vite's BASE_URL supplies, so the same build works under the base it was built with.
const NAVIGATE = 'prism:navigate';
const base = import.meta.env.BASE_URL.replace(/\/+$/, '');

export function currentPath(): string {
  let path = window.location.pathname;
  if (base && path.toLowerCase().startsWith(base.toLowerCase())) path = path.slice(base.length);
  if (!path.startsWith('/')) path = `/${path}`;
  return path.length > 1 ? path.replace(/\/+$/, '') : path;
}

export function href(path: string): string {
  return `${base}${path.startsWith('/') ? path : `/${path}`}`;
}

export function navigate(path: string, options: { replace?: boolean } = {}): void {
  const target = href(path);
  if (options.replace) window.history.replaceState(null, '', target);
  else window.history.pushState(null, '', target);
  window.dispatchEvent(new Event(NAVIGATE));
}

function subscribe(onChange: () => void): () => void {
  window.addEventListener('popstate', onChange);
  window.addEventListener(NAVIGATE, onChange);
  return () => {
    window.removeEventListener('popstate', onChange);
    window.removeEventListener(NAVIGATE, onChange);
  };
}

export function usePath(): string {
  return useSyncExternalStore(subscribe, currentPath, () => '/');
}

export const tenantSections = ['settings', 'policy', 'quotas'] as const;
export type TenantSection = (typeof tenantSections)[number];

export type Route =
  | { name: 'approvals' }
  | { name: 'approval'; run: string; request: string }
  | { name: 'questions' }
  | { name: 'runs' }
  | { name: 'run'; run: string }
  | { name: 'tenants' }
  | { name: 'tenant'; tenant: string }
  | { name: 'my-tenant'; section: TenantSection }
  | { name: 'not-found' };

function decode(segment: string): string | null {
  try {
    return decodeURIComponent(segment);
  } catch {
    return null;
  }
}

export function matchRoute(path: string): Route {
  if (path === '/' || path === '' || path === '/approvals') return { name: 'approvals' };
  if (path === '/questions') return { name: 'questions' };
  if (path === '/runs') return { name: 'runs' };
  if (path === '/tenants') return { name: 'tenants' };
  if (path === '/tenant') return { name: 'my-tenant', section: 'settings' };
  let match = /^\/approvals\/([^/]+)\/([^/]+)$/.exec(path);
  if (match?.[1] && match[2]) {
    const run = decode(match[1]);
    const request = decode(match[2]);
    return run && request ? { name: 'approval', run, request } : { name: 'not-found' };
  }
  match = /^\/runs\/([^/]+)$/.exec(path);
  if (match?.[1]) {
    const run = decode(match[1]);
    return run ? { name: 'run', run } : { name: 'not-found' };
  }
  match = /^\/tenants\/([^/]+)$/.exec(path);
  if (match?.[1]) {
    const tenant = decode(match[1]);
    return tenant ? { name: 'tenant', tenant } : { name: 'not-found' };
  }
  match = /^\/tenant\/([^/]+)$/.exec(path);
  if (match?.[1] && (tenantSections as readonly string[]).includes(match[1])) return { name: 'my-tenant', section: match[1] as TenantSection };
  return { name: 'not-found' };
}

export const approvalHref = (run: string, request: string) => `/approvals/${encodeURIComponent(run)}/${encodeURIComponent(request)}`;
export const runHref = (run: string) => `/runs/${encodeURIComponent(run)}`;
export const tenantHref = (tenant: string) => `/tenants/${encodeURIComponent(tenant)}`;
export const myTenantHref = (section: TenantSection) => `/tenant/${section}`;

type LinkProps = Omit<AnchorHTMLAttributes<HTMLAnchorElement>, 'href'> & { to: string };

/** A link inside the console: a real anchor (so it can be opened in a new tab) that navigates without a reload. */
export function Link({ to, onClick, ...rest }: LinkProps) {
  const handle = (event: MouseEvent<HTMLAnchorElement>) => {
    onClick?.(event);
    if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    navigate(to);
  };
  return <a href={href(to)} onClick={handle} {...rest} />;
}
