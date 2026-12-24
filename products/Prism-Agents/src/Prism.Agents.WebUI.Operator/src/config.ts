// Where the routes of Prism-Agents are: the prefix the host gave MapPrismAgents. The host that serves the console writes it into the page
// (<meta name="prism-agents-api">, MapPrismAgentsOperatorConsole); the page as built names /agents-api, as the samples map it.
export const DEFAULT_API_BASE = '/agents-api';

export function apiBase(doc: Document = document): string {
  const value = doc.querySelector('meta[name="prism-agents-api"]')?.getAttribute('content')?.trim();
  if (!value) return DEFAULT_API_BASE;
  return `/${value.replace(/^\/+|\/+$/g, '')}`.replace(/^\/$/, '');
}
