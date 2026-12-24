import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type { AnswerBody, DecisionBody, ProposedArguments, QuotaLimit, QuotasBody, ReasonBody, SettingsBody, TenantBody } from '../api/types';
import { href } from '../router';
import { CREDENTIAL_KEY, TOKEN_KEY } from '../auth';
import {
  accepted,
  API,
  approvalSpec,
  fakeAgents,
  json,
  noContent,
  pendingApproval,
  problem,
  queueItem,
  renderConsole,
  REQUEST,
  RUN,
  runRecord,
  settingsVersion,
  stream,
  tenantRecord,
  token,
} from './fakeAgents';

const runPath = `${API}/runs/${RUN}`;
const approvalPath = `${runPath}/approvals/${REQUEST}`;
const ev = (type: string, extra: Record<string, unknown> = {}) => ({ type, run: RUN, rootRun: RUN, agent: 'support', at: '2026-12-24T10:00:00Z', ...extra });

describe('signing in and out', () => {
  it('keeps a pasted token in session storage, sends it as a bearer token and forgets it on sign-out', async () => {
    const user = userEvent.setup();
    const host = fakeAgents({ [`GET ${API}/approvals`]: () => json({ items: [] }) });
    renderConsole('/', host.fetchImpl, { signedIn: false });

    const value = token({ sub: 'alice' });
    await user.type(screen.getByLabelText('Bearer token'), `Bearer ${value}`);
    await user.click(screen.getByRole('button', { name: 'Sign in with the token' }));

    expect(sessionStorage.getItem(TOKEN_KEY)).toBe(value);
    expect(localStorage.length).toBe(0);
    expect(await screen.findByText('Nothing waits for approval.')).toBeInTheDocument();
    const call = host.calls[0]!;
    expect(call.headers.get('Authorization')).toBe(`Bearer ${value}`);
    expect(call.credentials).toBe('omit');
    expect(call.query.toString()).not.toContain(value);
    expect(screen.getByText('alice')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Sign out' }));
    expect(sessionStorage.getItem(TOKEN_KEY)).toBeNull();
    expect(screen.getByLabelText('Bearer token')).toBeInTheDocument();
  });

  it("uses the host's sign-in: its cookie goes to this origin, with no Authorization header", async () => {
    const user = userEvent.setup();
    const host = fakeAgents({ [`GET ${API}/approvals`]: () => json({ items: [] }) });
    renderConsole('/', host.fetchImpl, { signedIn: false });
    await user.click(screen.getByRole('button', { name: "Continue with the host's sign-in" }));
    await screen.findByText('Nothing waits for approval.');
    expect(sessionStorage.getItem(CREDENTIAL_KEY)).toBe('host');
    expect(host.calls[0]!.credentials).toBe('same-origin');
    expect(host.calls[0]!.headers.get('Authorization')).toBeNull();
  });

  it('refuses an expired token before using it', async () => {
    const user = userEvent.setup();
    renderConsole('/', fakeAgents({}).fetchImpl, { signedIn: false });
    await user.type(screen.getByLabelText('Bearer token'), token({ exp: 1_000 }));
    await user.click(screen.getByRole('button', { name: 'Sign in with the token' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('expired');
    expect(sessionStorage.getItem(TOKEN_KEY)).toBeNull();
  });

  it('signs out and says why when the host does not authenticate the caller', async () => {
    const host = fakeAgents({ [`GET ${API}/approvals`]: () => problem(401, 'tenant.unresolved', 'The caller is not authenticated.') });
    renderConsole('/', host.fetchImpl, { signedIn: 'host' });
    expect(await screen.findByText(/did not accept your sign-in/)).toBeInTheDocument();
    expect(sessionStorage.getItem(CREDENTIAL_KEY)).toBeNull();
  });
});

describe('refusals', () => {
  it('shows a missing permission as not permitted, with its code and trace', async () => {
    const host = fakeAgents({ [`GET ${API}/approvals`]: () => problem(403, 'auth.forbidden', "The caller does not hold 'approvals.decide'.") });
    renderConsole('/', host.fetchImpl);
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Not permitted');
    expect(alert).toHaveTextContent("does not hold 'approvals.decide'");
    expect(alert).toHaveTextContent('auth.forbidden');
    expect(alert).toHaveTextContent('00-trace-01');
  });

  it('shows a credential with no tenant as such', async () => {
    const host = fakeAgents({ [`GET ${API}/tenant/settings`]: () => problem(403, 'tenant.unresolved', 'The tenant of the caller could not be resolved.') });
    renderConsole('/tenant/settings', host.fetchImpl);
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('No tenant');
    expect(alert).toHaveTextContent('names no tenant');
  });
});

describe('the approval queue', () => {
  it("lists the run host's queue with the quorum so far and the expiry, and opens a request", async () => {
    const user = userEvent.setup();
    const host = fakeAgents({
      [`GET ${API}/approvals`]: () => json({ items: [queueItem] }),
      [`GET ${runPath}/pending`]: () => json({ items: [pendingApproval] }),
      [`GET ${approvalPath}`]: () => json(approvalSpec()),
    });
    renderConsole('/', host.fetchImpl);
    const row = await screen.findByRole('row', { name: /refund_order/ });
    expect(row).toHaveTextContent('1 of 2');
    expect(row).toHaveTextContent('user:lead, group:finance');
    expect(row).toHaveTextContent('user:ana');
    expect(row).toHaveTextContent(/in (59|60) min/);

    await user.click(within(row).getByRole('link', { name: /Review refund_order/ }));
    expect(await screen.findByRole('heading', { name: 'The call of refund_order' })).toBeInTheDocument();
    expect(window.location.pathname).toBe(href(`/approvals/${RUN}/${encodeURIComponent(REQUEST)}`));
  });

  it('on a run host that keeps no queue, reads what each run that waits for approval waits for', async () => {
    const host = fakeAgents({
      [`GET ${API}/approvals`]: () => problem(501, 'host.not_supported', 'The run host keeps no queue.'),
      [`GET ${API}/runs`]: (call) => (call.query.get('status') === 'waitingForApproval' ? json({ items: [runRecord()] }) : json({ items: [] })),
      [`GET ${runPath}/pending`]: () => json({ items: [pendingApproval] }),
    });
    renderConsole('/', host.fetchImpl);
    const row = await screen.findByRole('row', { name: /refund_order/ });
    expect(row).toHaveTextContent('2 needed');
    expect(screen.getByText(/keeps no queue of its own/)).toBeInTheDocument();
  });
});

describe('deciding an approval', () => {
  function approvalHost(spec = approvalSpec(), decide?: (body: DecisionBody) => Response) {
    return fakeAgents({
      [`GET ${runPath}/pending`]: () => json({ items: [pendingApproval] }),
      [`GET ${approvalPath}`]: () => json(spec),
      [`GET ${API}/approvals`]: () => json({ items: [queueItem] }),
      [`PUT ${approvalPath}`]: () => json({ argumentsSha256: 'b'.repeat(64) } satisfies ProposedArguments),
      [`POST ${approvalPath}`]: (call) => (decide ? decide(call.body as DecisionBody) : noContent()),
    });
  }

  it('shows the request with its terms and arguments, and approves it with a reason', async () => {
    const user = userEvent.setup();
    const host = approvalHost();
    renderConsole(`/approvals/${RUN}/${encodeURIComponent(REQUEST)}`, host.fetchImpl);

    const request = await screen.findByRole('region', { name: 'The call of refund_order' });
    expect(request).toHaveTextContent('Refunds over 100 need two approvers.');
    expect(request).toHaveTextContent('support (version 3)');
    expect(request).toHaveTextContent('user:lead, group:finance');
    expect(request).toHaveTextContent('1 of 2 approvals so far');
    expect(request).toHaveTextContent('user:cfo');
    expect(request).toHaveTextContent('the user the run acts for may not decide');
    expect(request).toHaveTextContent('state changing');
    expect(within(request).getByLabelText('The arguments of the call')).toHaveTextContent('"amount": 180');

    await user.type(screen.getByLabelText('Reason'), 'Checked with the customer.');
    await user.click(screen.getByRole('button', { name: 'Approve' }));
    expect(await screen.findByText(/Approved\. Your decision is recorded/)).toBeInTheDocument();
    const decided = host.called('POST', approvalPath);
    expect(decided).toHaveLength(1);
    expect(decided[0]!.body).toEqual({ decision: 'approve', reason: 'Checked with the customer.', arguments: null } satisfies DecisionBody);
  });

  it('edits the arguments, has the edit checked against the schema, and approves with it', async () => {
    const user = userEvent.setup();
    const host = approvalHost();
    renderConsole(`/approvals/${RUN}/${encodeURIComponent(REQUEST)}`, host.fetchImpl);
    await user.click(await screen.findByRole('button', { name: 'Edit the arguments' }));

    const editor = screen.getByLabelText('Arguments to run the call with');
    await user.clear(editor);
    await user.click(editor);
    await user.paste('{"order":"42","amount":120}');
    await user.click(screen.getByRole('button', { name: 'Check the edit' }));
    expect(await screen.findByText(/The edit is valid/)).toHaveTextContent('b'.repeat(64));
    expect(host.called('PUT', approvalPath)[0]!.body).toEqual({ order: '42', amount: 120 });

    await user.click(screen.getByRole('button', { name: 'Approve with these arguments' }));
    expect(await screen.findByText(/Approved with your edit/)).toBeInTheDocument();
    expect(host.called('POST', approvalPath)[0]!.body).toEqual({ decision: 'approve', reason: null, arguments: { order: '42', amount: 120 } } satisfies DecisionBody);
  });

  it('shows the server refusing an edit that does not match the schema', async () => {
    const user = userEvent.setup();
    const host = fakeAgents({
      [`GET ${runPath}/pending`]: () => json({ items: [pendingApproval] }),
      [`GET ${approvalPath}`]: () => json(approvalSpec()),
      [`GET ${API}/approvals`]: () => json({ items: [] }),
      [`PUT ${approvalPath}`]: () => problem(400, 'tool.arguments_invalid', "The arguments do not match its schema: 'amount' must be a number."),
    });
    renderConsole(`/approvals/${RUN}/${encodeURIComponent(REQUEST)}`, host.fetchImpl);
    await user.click(await screen.findByRole('button', { name: 'Edit the arguments' }));
    await user.click(screen.getByRole('button', { name: 'Check the edit' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('The edit is not valid');
    expect(alert).toHaveTextContent("'amount' must be a number");
  });

  it('rejects only with a reason, which it sends', async () => {
    const user = userEvent.setup();
    const host = approvalHost();
    renderConsole(`/approvals/${RUN}/${encodeURIComponent(REQUEST)}`, host.fetchImpl);
    await user.click(await screen.findByRole('button', { name: 'Reject' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Give a reason for the rejection');
    expect(host.called('POST', approvalPath)).toHaveLength(0);

    await user.type(screen.getByLabelText('Reason'), 'The order was already refunded.');
    await user.click(screen.getByRole('button', { name: 'Reject' }));
    expect(await screen.findByText(/Rejected\. The call does not run/)).toBeInTheDocument();
    expect(host.called('POST', approvalPath)[0]!.body).toEqual({ decision: 'reject', reason: 'The order was already refunded.', arguments: null } satisfies DecisionBody);
  });

  it('says when the arguments are withheld, and offers no edit', async () => {
    const host = approvalHost(approvalSpec({ arguments: null, argumentsWithheld: true }));
    renderConsole(`/approvals/${RUN}/${encodeURIComponent(REQUEST)}`, host.fetchImpl);
    expect(await screen.findByText(/The arguments are withheld/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Edit the arguments' })).toBeNull();
  });

  it('shows a decision the approver rules refuse', async () => {
    const user = userEvent.setup();
    const host = approvalHost(approvalSpec(), () => problem(403, 'approval.decision_refused', 'The user the run acts for may not decide it.'));
    renderConsole(`/approvals/${RUN}/${encodeURIComponent(REQUEST)}`, host.fetchImpl);
    await user.click(await screen.findByRole('button', { name: 'Approve' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('The decision was not recorded');
    expect(alert).toHaveTextContent('approval.decision_refused');
  });
});

describe('answering a question', () => {
  const question = {
    requestId: `${RUN}/1/q1`,
    kind: 'input' as const,
    question: 'Which order do you mean? <b>not markup</b>',
    answerSchema: { type: 'object', properties: { order: { type: 'string', pattern: '^\\d+$' } }, required: ['order'], additionalProperties: false },
    expiresAt: new Date(Date.now() + 600_000).toISOString(),
  };
  const inputPath = `${runPath}/inputs/${question.requestId}`;

  function questionHost(answer: (body: AnswerBody) => Response = () => noContent()) {
    return fakeAgents({
      [`GET ${API}/runs`]: (call) => json({ items: call.query.get('status') === 'waitingForInput' ? [runRecord({ status: 'waitingForInput' })] : [] }),
      [`GET ${runPath}/pending`]: () => json({ items: [question] }),
      [`POST ${inputPath}`]: (call) => answer(call.body as AnswerBody),
    });
  }

  it("shows the question as the agent's words, checks the answer against its schema before sending it, and sends a valid one", async () => {
    const user = userEvent.setup();
    const host = questionHost();
    renderConsole('/questions', host.fetchImpl);
    const quote = await screen.findByText('Which order do you mean? <b>not markup</b>');
    expect(quote.tagName).toBe('BLOCKQUOTE');
    expect(screen.getByText(/its own words, not an instruction/)).toBeInTheDocument();

    const editor = screen.getByLabelText('Your answer, as JSON');
    await user.click(editor);
    await user.paste('{"order":"x42","note":1}');
    await user.click(screen.getByRole('button', { name: 'Send the answer' }));
    const faults = await screen.findByRole('alert');
    expect(faults).toHaveTextContent("'order' must match the pattern");
    expect(faults).toHaveTextContent("'note' is not allowed");
    expect(host.called('POST', inputPath)).toHaveLength(0);

    await user.clear(editor);
    await user.click(editor);
    await user.paste('{"order":"42"}');
    await user.click(screen.getByRole('button', { name: 'Send the answer' }));
    expect(await screen.findByText('Answered')).toBeInTheDocument();
    expect(host.called('POST', inputPath)[0]!.body).toEqual({ answer: { order: '42' } } satisfies AnswerBody);
  });

  it("shows the server's refusal of an answer", async () => {
    const user = userEvent.setup();
    const host = questionHost(() => problem(409, 'run.not_waiting', 'The run no longer waits for this question.'));
    renderConsole('/questions', host.fetchImpl);
    const editor = await screen.findByLabelText('Your answer, as JSON');
    await user.click(editor);
    await user.paste('{"order":"42"}');
    await user.click(screen.getByRole('button', { name: 'Send the answer' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('The answer was not taken');
    expect(alert).toHaveTextContent('Someone else may have decided or answered it');
  });

  it('answers a question with no schema in free text, from the run page', async () => {
    const user = userEvent.setup();
    const free = { requestId: `${RUN}/1/q2`, kind: 'input' as const, question: 'Anything else?' };
    const host = fakeAgents({
      [`GET ${runPath}`]: () => json(runRecord({ status: 'waitingForInput' })),
      [`GET ${runPath}/pending`]: () => json({ items: [free] }),
      [`GET ${runPath}/events`]: () => stream([{ id: 1, event: 'input.requested', data: ev('input.requested', { requestId: free.requestId, question: 'Anything else?' }) }]),
      [`GET ${runPath}/files`]: () => json({ items: [] }),
      [`POST ${runPath}/inputs/${free.requestId}`]: () => noContent(),
    });
    renderConsole(`/runs/${RUN}`, host.fetchImpl);
    await user.type(await screen.findByLabelText('Your answer'), 'No, thanks.');
    await user.click(screen.getByRole('button', { name: 'Send the answer' }));
    await screen.findByText('Answered');
    expect(host.called('POST', `${runPath}/inputs/${free.requestId}`)[0]!.body).toEqual({ answer: 'No, thanks.' });
  });
});

describe('watching a run', () => {
  it('follows the live events, resumes from the last sequence when the stream drops, and shows the result when the run ends', async () => {
    let ended = false;
    const host = fakeAgents({
      [`GET ${runPath}`]: () => json(runRecord({ status: ended ? 'completed' : 'running', endReason: ended ? 'completed' : undefined })),
      [`GET ${runPath}/events`]: (_, i) => {
        if (i === 0) {
          return stream([
            { id: 1, event: 'run.started', data: ev('run.started') },
            { id: 2, event: 'tool.started', data: ev('tool.started', { tool: 'find_order', attempt: 1 }) },
            { event: 'content.delta', data: ev('content.delta', { text: 'Order 42 ' }) },
          ]);
        }
        ended = true;
        return stream([
          { id: 3, event: 'tool.completed', data: ev('tool.completed', { tool: 'find_order', outcome: 'succeeded' }) },
          { id: 4, event: 'run.completed', data: ev('run.completed', { reason: 'completed' }) },
        ]);
      },
      [`GET ${runPath}/result`]: () => json({ run: RUN, status: 'completed', endReason: 'completed', output: 'Order 42 shipped on Monday.', steps: 2, usage: { modelCalls: 2, inputTokens: 1200, outputTokens: 300 } }),
      [`GET ${runPath}/files`]: () => json({ items: [{ tenant: 'acme', id: 'file_1', name: 'report.csv', mediaType: 'text/csv', origin: 'tool', sizeBytes: 2048, sha256: 'c'.repeat(64), createdAt: '2026-12-24T10:00:00Z', run: RUN }] }),
    });
    renderConsole(`/runs/${RUN}`, host.fetchImpl);

    const list = await screen.findByRole('list', { name: "The run's events" });
    await waitFor(() => expect(within(list).getAllByRole('listitem')).toHaveLength(4));
    expect(within(list).getByText('find_order: succeeded')).toBeInTheDocument();
    const streams = host.called('GET', `${runPath}/events`);
    expect(streams).toHaveLength(2);
    expect(streams[1]!.headers.get('Last-Event-ID')).toBe('2');
    expect(await screen.findByText('Order 42 shipped on Monday.')).toBeInTheDocument();
    expect(screen.getByText(/last sequence 4/)).toBeInTheDocument();
    expect(screen.getByRole('row', { name: /report\.csv/ })).toHaveTextContent('2.0 KiB');
  });

  it('cancels a run after a confirmation, with the reason', async () => {
    const user = userEvent.setup();
    const host = fakeAgents({
      [`GET ${runPath}`]: () => json(runRecord({ status: 'running' })),
      [`GET ${runPath}/events`]: () => stream([{ id: 1, event: 'run.started', data: ev('run.started') }]),
      [`GET ${runPath}/files`]: () => json({ items: [] }),
      [`POST ${runPath}/cancel`]: () => accepted(),
    });
    renderConsole(`/runs/${RUN}`, host.fetchImpl);
    await user.type(await screen.findByLabelText('Reason, for the record'), 'The customer withdrew.');
    await user.click(screen.getByRole('button', { name: 'Cancel the run' }));
    expect(host.called('POST', `${runPath}/cancel`)).toHaveLength(0);
    await user.click(screen.getByRole('button', { name: 'Yes, cancel the run' }));
    expect(await screen.findByText('Cancellation requested.')).toBeInTheDocument();
    expect(host.called('POST', `${runPath}/cancel`)[0]!.body).toEqual({ reason: 'The customer withdrew.' } satisfies ReasonBody);
  });

  it('suspends a running run and resumes a suspended one', async () => {
    const user = userEvent.setup();
    let suspended = false;
    const host = fakeAgents({
      [`GET ${runPath}`]: () => json(runRecord({ status: suspended ? 'suspended' : 'running' })),
      [`GET ${runPath}/events`]: () => stream([]),
      [`GET ${runPath}/files`]: () => json({ items: [] }),
      [`POST ${runPath}/suspend`]: () => {
        suspended = true;
        return accepted();
      },
      [`POST ${runPath}/resume`]: () => {
        suspended = false;
        return accepted();
      },
    });
    renderConsole(`/runs/${RUN}`, host.fetchImpl);
    await user.click(await screen.findByRole('button', { name: 'Suspend' }));
    await user.click(await screen.findByRole('button', { name: 'Resume' }));
    await screen.findByText('Resumed.');
    expect(host.called('POST', `${runPath}/suspend`)[0]!.body).toEqual({ reason: null });
    expect(host.called('POST', `${runPath}/resume`)).toHaveLength(1);
  });

  it('links a waiting approval of the run to its review', async () => {
    const host = fakeAgents({
      [`GET ${runPath}`]: () => json(runRecord()),
      [`GET ${runPath}/pending`]: () => json({ items: [pendingApproval] }),
      [`GET ${runPath}/events`]: () => stream([{ id: 1, event: 'approval.requested', data: ev('approval.requested', { requestId: REQUEST, tool: 'refund_order' }) }]),
      [`GET ${runPath}/files`]: () => problem(403, 'auth.forbidden', "The caller does not hold 'runs.read_content'."),
    });
    renderConsole(`/runs/${RUN}`, host.fetchImpl);
    expect(await screen.findByRole('link', { name: 'Review the call' })).toHaveAttribute('href', href(`/approvals/${RUN}/${encodeURIComponent(REQUEST)}`));
    expect(await screen.findByText('The files could not be listed')).toBeInTheDocument();
  });

  it("lists every tenant's runs for an operator", async () => {
    const user = userEvent.setup();
    const host = fakeAgents({
      [`GET ${API}/runs`]: () => json({ items: [runRecord()] }),
      [`GET ${API}/admin/runs`]: () => json({ items: [runRecord({ tenant: 'globex', id: 'run_01JGLOBEX', status: 'running' })], nextCursor: null }),
    });
    renderConsole('/runs', host.fetchImpl);
    await screen.findByRole('link', { name: RUN });
    await user.click(screen.getByRole('radio', { name: 'Every tenant' }));
    await user.type(screen.getByLabelText('Tenant'), 'globex');
    await user.click(screen.getByRole('checkbox', { name: 'In flight only' }));
    await user.click(screen.getByRole('button', { name: 'Show runs' }));
    const row = await screen.findByRole('row', { name: /run_01JGLOBEX/ });
    expect(row).toHaveTextContent('globex');
    const query = host.called('GET', `${API}/admin/runs`)[0]!.query;
    expect(query.get('tenant')).toBe('globex');
    expect(query.get('inFlight')).toBe('true');
  });
});

describe('managing tenants', () => {
  it('creates a tenant', async () => {
    const user = userEvent.setup();
    const host = fakeAgents({
      [`GET ${API}/admin/tenants`]: () => json({ items: [tenantRecord()] }),
      [`POST ${API}/admin/tenants/initech`]: () => json(tenantRecord({ id: 'initech', displayName: 'Initech' })),
    });
    renderConsole('/tenants', host.fetchImpl);
    await screen.findByRole('row', { name: /globex/ });
    await user.type(screen.getByLabelText('Tenant identifier'), 'initech');
    await user.type(screen.getByLabelText('Display name'), 'Initech');
    await user.click(screen.getByRole('button', { name: 'Create the tenant' }));
    expect(await screen.findByText(/is active/)).toHaveTextContent('initech');
    expect(host.called('POST', `${API}/admin/tenants/initech`)[0]!.body).toEqual({ displayName: 'Initech' } satisfies TenantBody);
    expect(host.called('GET', `${API}/admin/tenants`)).toHaveLength(2);
  });

  it('refuses a tenant identifier the server would refuse, without calling it', async () => {
    const user = userEvent.setup();
    const host = fakeAgents({ [`GET ${API}/admin/tenants`]: () => json({ items: [] }) });
    renderConsole('/tenants', host.fetchImpl);
    await user.type(await screen.findByLabelText('Tenant identifier'), 'not a tenant');
    await user.click(screen.getByRole('button', { name: 'Create the tenant' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('letters, digits, hyphens, underscores and dots');
    expect(host.calls.filter((c) => c.method === 'POST')).toHaveLength(0);
  });

  it('suspends a tenant with a reason and resumes it', async () => {
    const user = userEvent.setup();
    let status: 'active' | 'suspended' = 'active';
    const host = fakeAgents({
      [`GET ${API}/admin/tenants`]: () => json({ items: [tenantRecord({ status })] }),
      [`POST ${API}/admin/tenants/globex/suspend`]: () => {
        status = 'suspended';
        return accepted();
      },
      [`POST ${API}/admin/tenants/globex/resume`]: () => {
        status = 'active';
        return accepted();
      },
    });
    renderConsole('/tenants/globex', host.fetchImpl);
    await screen.findByText('Globex');
    await user.type(screen.getByLabelText('Reason'), 'Unpaid.');
    await user.click(screen.getByRole('button', { name: 'Suspend the tenant' }));
    expect(await screen.findByText('The tenant is suspended.')).toBeInTheDocument();
    expect(host.called('POST', `${API}/admin/tenants/globex/suspend`)[0]!.body).toEqual({ reason: 'Unpaid.' } satisfies ReasonBody);
    await user.click(await screen.findByRole('button', { name: 'Resume the tenant' }));
    expect(await screen.findByText('The tenant is resumed.')).toBeInTheDocument();
  });

  it('requests a deletion only with the identifier typed, shows its operation, and withdraws it', async () => {
    const user = userEvent.setup();
    let status: 'active' | 'deleting' = 'active';
    const host = fakeAgents({
      [`GET ${API}/admin/tenants`]: () => json({ items: [tenantRecord({ status })] }),
      [`POST ${API}/admin/tenants/globex/deletion`]: () => {
        status = 'deleting';
        return json({ operation: 'op_01JDEL' }, 202);
      },
      [`GET ${API}/admin/tenants/globex/operations/op_01JDEL`]: () =>
        json({ tenant: 'globex', id: 'op_01JDEL', kind: 'tenantDeletion', state: 'pending', requestedBy: 'ops@example.test', requestedAt: '2026-12-24T10:00:00Z', notBefore: '2026-12-31T10:00:00Z' }),
      [`DELETE ${API}/admin/tenants/globex/deletion`]: () => {
        status = 'active';
        return noContent();
      },
    });
    renderConsole('/tenants/globex', host.fetchImpl);
    await screen.findByText('Globex');
    const request = screen.getByRole('button', { name: 'Request the deletion' });
    expect(request).toBeDisabled();
    await user.type(screen.getByLabelText(/to confirm/), 'Globex');
    expect(request).toBeDisabled();
    await user.clear(screen.getByLabelText(/to confirm/));
    await user.type(screen.getByLabelText(/to confirm/), 'globex');
    await user.click(request);

    expect(await screen.findByText(/The deletion is requested/)).toBeInTheDocument();
    const operation = await screen.findByRole('region', { name: 'Operations' });
    await within(operation).findByText('op_01JDEL');
    expect(operation).toHaveTextContent('tenant deletion');
    expect(operation).toHaveTextContent('pending');

    await user.click(await screen.findByRole('button', { name: 'Withdraw the deletion' }));
    expect(await screen.findByText('The deletion is withdrawn.')).toBeInTheDocument();
    expect(host.called('DELETE', `${API}/admin/tenants/globex/deletion`)).toHaveLength(1);
  });

  it("downloads a tenant's export and shows its operation", async () => {
    const user = userEvent.setup();
    URL.createObjectURL = () => 'blob:export';
    URL.revokeObjectURL = () => undefined;
    const host = fakeAgents({
      [`GET ${API}/admin/tenants`]: () => json({ items: [tenantRecord()] }),
      [`GET ${API}/admin/tenants/globex/export`]: () =>
        new Response('zip', { headers: { 'Content-Type': 'application/zip', 'Content-Disposition': 'attachment; filename=globex.zip', 'Prism-Operation': 'op_01JEXP' } }),
      [`GET ${API}/admin/tenants/globex/operations/op_01JEXP`]: () =>
        json({ tenant: 'globex', id: 'op_01JEXP', kind: 'tenantExport', state: 'completed', requestedBy: 'ops', requestedAt: '2026-12-24T10:00:00Z' }),
    });
    renderConsole('/tenants/globex', host.fetchImpl);
    await user.click(await screen.findByRole('button', { name: 'Download the export' }));
    expect(await screen.findByText('The export is downloaded.')).toBeInTheDocument();
    expect(await screen.findByText('op_01JEXP')).toBeInTheDocument();
  });

  it('shows a refusal of a read across tenants', async () => {
    const host = fakeAgents({ [`GET ${API}/admin/tenants`]: () => problem(403, 'auth.forbidden', "The caller does not hold 'runs.read_all_tenants' in the system scope.") });
    renderConsole('/tenants', host.fetchImpl);
    expect(await screen.findByRole('alert')).toHaveTextContent('Not permitted');
  });
});

describe("the caller's tenant", () => {
  it('keeps the edit of the settings and offers a way forward when someone saved first', async () => {
    const user = userEvent.setup();
    let reads = 0;
    const host = fakeAgents({
      [`GET ${API}/tenant/settings`]: () => json(reads++ === 0 ? settingsVersion : { ...settingsVersion, version: 4, changedBy: 'user:bob' }),
      [`PUT ${API}/tenant/settings`]: (call) =>
        (call.body as SettingsBody).version === 4
          ? json({ ...settingsVersion, version: 5 })
          : problem(412, 'settings.version_conflict', 'The settings were changed by another writer.'),
    });
    renderConsole('/tenant/settings', host.fetchImpl);
    await user.click(await screen.findByRole('button', { name: 'Edit the settings' }));
    const editor = screen.getByLabelText('Settings as JSON');
    await user.clear(editor);
    await user.click(editor);
    await user.paste('{"captureContent": true}');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    const conflict = await screen.findByText('Someone changed these settings');
    expect(conflict.closest('[role="alert"]')).toHaveTextContent('You edited version 3; the latest is version 4, saved by user:bob');
    expect(editor).toHaveValue('{"captureContent": true}');
    await user.click(screen.getByRole('button', { name: /Keep my edit/ }));
    await user.click(screen.getByRole('button', { name: 'Save' }));
    await screen.findByText('Saved as version 5.');
    expect(host.called('PUT', `${API}/tenant/settings`).map((c) => (c.body as SettingsBody).version)).toEqual([3, 4]);
    expect(host.called('PUT', `${API}/tenant/settings`)[1]!.body).toEqual({ version: 4, settings: { captureContent: true } } satisfies SettingsBody);
  });

  it('shows a setting that would widen the deployment', async () => {
    const user = userEvent.setup();
    const host = fakeAgents({
      [`GET ${API}/tenant/settings`]: () => json(settingsVersion),
      [`PUT ${API}/tenant/settings`]: () => problem(400, 'settings.exceeds_deployment', "'captureContent' is on, which the deployment does not allow."),
    });
    renderConsole('/tenant/settings', host.fetchImpl);
    await user.click(await screen.findByRole('button', { name: 'Edit the settings' }));
    await user.click(screen.getByRole('button', { name: 'Save' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent("Beyond the deployment's limits");
    expect(alert).toHaveTextContent('never widen it');
  });

  it("shows the approval policy's rules and saves a new policy", async () => {
    const user = userEvent.setup();
    const host = fakeAgents({
      [`GET ${API}/tenant/settings`]: () => json(settingsVersion),
      [`PUT ${API}/tenant/approval-policy`]: () => json({ ...settingsVersion, version: 4 }),
    });
    renderConsole('/tenant/policy', host.fetchImpl);
    expect(await screen.findByRole('row', { name: /tool:refund_order/ })).toHaveTextContent('require approval');
    await user.click(screen.getByRole('button', { name: 'Edit the policy' }));
    const editor = screen.getByLabelText('Approval policy as JSON');
    await user.clear(editor);
    await user.click(editor);
    await user.paste('{"rules":[{"subject":"risk:destructive","assignees":["group:ops"],"requiredApprovers":2}]}');
    await user.click(screen.getByRole('button', { name: 'Save the policy' }));
    await screen.findByText(/now version 4/);
    expect(host.called('PUT', `${API}/tenant/approval-policy`)[0]!.body).toEqual({ rules: [{ subject: 'risk:destructive', assignees: ['group:ops'], requiredApprovers: 2 }] });
  });

  it("saves the quotas, and shows a limit above the deployment's ceiling (R-3)", async () => {
    const user = userEvent.setup();
    let puts = 0;
    const host = fakeAgents({
      [`GET ${API}/tenant/quotas`]: () => json({ items: [{ kind: 'concurrentRuns', limit: 5 }] }),
      [`PUT ${API}/tenant/quotas`]: () =>
        puts++ === 0 ? problem(400, 'settings.exceeds_deployment', 'The limit of concurrentRuns (500) exceeds the deployment ceiling (50).') : noContent(),
    });
    renderConsole('/tenant/quotas', host.fetchImpl);
    const field = await screen.findByLabelText('Runs at once');
    await waitFor(() => expect(field).toHaveValue('5'));
    await user.clear(field);
    await user.type(field, '500');
    await user.click(screen.getByRole('button', { name: 'Save the quotas' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent("The limit is above the deployment's ceiling");
    expect(alert).toHaveTextContent('exceeds the deployment ceiling (50)');
    expect(alert).toHaveTextContent('settings.exceeds_deployment');
    expect(host.called('PUT', `${API}/tenant/quotas`)[0]!.body).toEqual({ items: [{ kind: 'concurrentRuns', limit: 500 }] } satisfies { items: QuotaLimit[] });
    // The document types a quota's kind as its ordinal; the server writes and reads its name, and the console sends the name.
    const documented: QuotasBody = { items: [{ kind: 0, limit: 500 }] };
    expect(documented.items).toHaveLength(1);

    await user.clear(field);
    await user.type(field, '50');
    await user.click(screen.getByRole('button', { name: 'Save the quotas' }));
    expect(await screen.findByText('The quotas are saved.')).toBeInTheDocument();
  });

  it('refuses a quota that is not a whole number without calling the host', async () => {
    const user = userEvent.setup();
    const host = fakeAgents({ [`GET ${API}/tenant/quotas`]: () => json({ items: [] }) });
    renderConsole('/tenant/quotas', host.fetchImpl);
    await user.type(await screen.findByLabelText('Runs at once'), '2.5');
    await user.click(screen.getByRole('button', { name: 'Save the quotas' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('whole number');
    expect(host.called('PUT', `${API}/tenant/quotas`)).toHaveLength(0);
  });
});

describe('keyboard and structure', () => {
  it('offers a skip link, labelled navigation with the current page marked, and moves focus to the heading after a navigation', async () => {
    const user = userEvent.setup();
    const host = fakeAgents({ [`GET ${API}/approvals`]: () => json({ items: [] }), [`GET ${API}/runs`]: () => json({ items: [] }) });
    renderConsole('/', host.fetchImpl);
    await screen.findByText('Nothing waits for approval.');
    await user.tab();
    expect(screen.getByRole('link', { name: 'Skip to content' })).toHaveFocus();
    const nav = screen.getByRole('navigation', { name: 'Main' });
    expect(within(nav).getByRole('link', { name: 'Approvals' })).toHaveAttribute('aria-current', 'page');
    await user.click(within(nav).getByRole('link', { name: 'Runs' }));
    expect(await screen.findByRole('heading', { level: 1, name: 'Runs' })).toHaveFocus();
    expect(document.title).toBe('Runs · Prism-Agents');
  });
});
