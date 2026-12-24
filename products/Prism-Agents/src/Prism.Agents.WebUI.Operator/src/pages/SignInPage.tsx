import { useId, useState, type FormEvent } from 'react';
import { readClaims, useAuth } from '../auth';

/** How the operator proves who they are. The console adds no authentication: it uses the host's sign-in, or a token the host accepts. */
export function SignInPage() {
  const { signIn, notice } = useAuth();
  const [value, setValue] = useState('');
  const [problem, setProblem] = useState<string | null>(null);
  const tokenId = useId();
  const helpId = useId();

  const submit = (event: FormEvent) => {
    event.preventDefault();
    const token = value.trim().replace(/^Bearer\s+/i, '');
    if (!token) {
      setProblem('Paste a bearer token.');
      return;
    }
    const claims = readClaims(token);
    if (claims?.expires && claims.expires.getTime() < Date.now()) {
      setProblem(`This token expired at ${claims.expires.toLocaleString()}.`);
      return;
    }
    setProblem(null);
    signIn({ kind: 'token', token });
  };

  return (
    <main className="signin" id="main">
      <div className="signin-card">
        <h1>
          <span className="brand-mark" aria-hidden="true" />
          Prism-Agents operator console
        </h1>
        <p className="muted">
          Decide tool calls that wait for approval, answer the questions agents ask, watch runs and manage tenants, through the routes of the host that
          serves this console.
        </p>
        {notice && (
          <div className="notice notice-warn" role="status">
            <p>{notice}</p>
          </div>
        )}

        <section aria-labelledby={`${helpId}-host`} className="signin-option">
          <h2 id={`${helpId}-host`}>Use the host's sign-in</h2>
          <p className="field-help">
            When you are signed in to this host in this browser, its cookie identifies you. The console sends it to this host only.
          </p>
          <button type="button" className="button button-primary" onClick={() => signIn({ kind: 'host' })}>
            Continue with the host's sign-in
          </button>
        </section>

        <section aria-labelledby={`${helpId}-token`} className="signin-option">
          <h2 id={`${helpId}-token`}>Or paste a bearer token</h2>
          <form onSubmit={submit} noValidate>
            <label htmlFor={tokenId}>Bearer token</label>
            <textarea
              id={tokenId}
              className="token-input"
              value={value}
              onChange={(e) => setValue(e.target.value)}
              rows={4}
              autoComplete="off"
              autoCapitalize="off"
              spellCheck={false}
              aria-describedby={helpId}
              aria-invalid={problem ? true : undefined}
            />
            <p id={helpId} className="field-help">
              A token your identity provider issued for this host. It is kept in this tab only, and sent only to this host, in the Authorization header.
            </p>
            {problem && (
              <p className="field-error" role="alert">
                {problem}
              </p>
            )}
            <button type="submit" className="button">
              Sign in with the token
            </button>
          </form>
        </section>
      </div>
    </main>
  );
}
