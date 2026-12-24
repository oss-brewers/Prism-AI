import { useEffect, useRef } from 'react';
import { readClaims, useAuth } from './auth';
import { ApprovalPage } from './pages/ApprovalPage';
import { ApprovalsPage } from './pages/ApprovalsPage';
import { MyTenantPage } from './pages/MyTenantPage';
import { QuestionsPage } from './pages/QuestionsPage';
import { RunPage } from './pages/RunPage';
import { RunsPage } from './pages/RunsPage';
import { SignInPage } from './pages/SignInPage';
import { TenantPage } from './pages/TenantPage';
import { TenantsPage } from './pages/TenantsPage';
import { Link, matchRoute, usePath, type Route } from './router';

export function App() {
  const { credential } = useAuth();
  return credential ? <Console /> : <SignInPage />;
}

function titleOf(route: Route): string {
  switch (route.name) {
    case 'approvals':
      return 'Approvals';
    case 'approval':
      return 'An approval';
    case 'questions':
      return 'Questions';
    case 'runs':
      return 'Runs';
    case 'run':
      return `Run ${route.run}`;
    case 'tenants':
      return 'Tenants';
    case 'tenant':
      return `Tenant ${route.tenant}`;
    case 'my-tenant':
      return 'Your tenant';
    default:
      return 'Not found';
  }
}

/** Which item of the main navigation a route belongs to. */
function sectionOf(route: Route): string {
  switch (route.name) {
    case 'approvals':
    case 'approval':
      return 'approvals';
    case 'run':
      return 'runs';
    case 'tenant':
      return 'tenants';
    default:
      return route.name;
  }
}

const sections = [
  { key: 'approvals', to: '/', label: 'Approvals' },
  { key: 'questions', to: '/questions', label: 'Questions' },
  { key: 'runs', to: '/runs', label: 'Runs' },
  { key: 'my-tenant', to: '/tenant/settings', label: 'Your tenant' },
  { key: 'tenants', to: '/tenants', label: 'Tenants' },
];

function Console() {
  const { credential, signOut } = useAuth();
  const path = usePath();
  const route = matchRoute(path);
  const heading = useRef<HTMLHeadingElement>(null);
  const first = useRef(true);
  const who = credential?.kind === 'token' ? (readClaims(credential.token)?.subject ?? 'Signed in with a token') : "Signed in with the host's sign-in";

  useEffect(() => {
    document.title = `${titleOf(route)} · Prism-Agents`;
    // Move focus to the page's heading after a navigation, so that a screen reader announces the new page.
    if (first.current) first.current = false;
    else heading.current?.focus();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [path]);

  const current = sectionOf(route);
  return (
    <div className="app">
      <a className="skip-link" href="#main">
        Skip to content
      </a>
      <header className="topbar">
        <Link to="/" className="brand">
          <span className="brand-mark" aria-hidden="true" />
          Prism-Agents
        </Link>
        <nav aria-label="Main" className="topnav">
          {sections.map((s) => (
            <Link key={s.key} to={s.to} aria-current={current === s.key ? 'page' : undefined}>
              {s.label}
            </Link>
          ))}
        </nav>
        <div className="topbar-user">
          <span className="muted small user-name">{who}</span>
          <button type="button" className="button button-quiet" onClick={() => signOut()}>
            Sign out
          </button>
        </div>
      </header>

      <main id="main" className="content">
        <div className="page-head">
          <h1 ref={heading} tabIndex={-1}>
            {titleOf(route)}
          </h1>
        </div>
        <PageView route={route} />
      </main>
    </div>
  );
}

function PageView({ route }: { route: Route }) {
  switch (route.name) {
    case 'approvals':
      return <ApprovalsPage />;
    case 'approval':
      return <ApprovalPage run={route.run} request={route.request} />;
    case 'questions':
      return <QuestionsPage />;
    case 'runs':
      return <RunsPage />;
    case 'run':
      return <RunPage run={route.run} />;
    case 'tenants':
      return <TenantsPage />;
    case 'tenant':
      return <TenantPage tenant={route.tenant} />;
    case 'my-tenant':
      return <MyTenantPage section={route.section} />;
    default:
      return (
        <p>
          There is no page here. <Link to="/">Go to the approvals</Link>.
        </p>
      );
  }
}
