// A believable workspace for the mock server (L10, section 10): solutions with designs of each kind, apps, runs, inbox items, members and a
// node catalogue. The names are invented; the shapes are those of api/pending.ts.
import type { Row } from './db';

export const seedWorkspace = 'default';

const at = (minutesAgo: number) => new Date(Date.UTC(2026, 11, 24, 10, 0, 0) - minutesAgo * 60_000).toISOString();
const dana = { id: 'usr_dana', name: 'Dana Ilić' };
const sam = { id: 'usr_sam', name: 'Sam Okafor' };

export function emptyDocument(kind: string) {
  return { schemaVersion: '2.0', kind, settings: {}, variables: { conversation: [], environment: [] }, nodes: [], edges: [], layout: {} };
}

export function seed(): Record<string, Row[]> {
  const ws = seedWorkspace;
  return {
    me: [{
      id: dana.id, name: dana.name, email: 'dana@example.test',
      workspaces: [
        { id: 'wsp_default', slug: ws, name: 'Customer care', role: 'owner' },
        { id: 'wsp_finance', slug: 'finance', name: 'Finance operations', role: 'viewer' },
      ],
      mfa: { enrolled: true, methods: ['passkey'] },
      isOperator: true,
      canCreateWorkspaces: true,
      locale: 'en-GB',
    }],
    userSessions: [
      { id: 'uss_here', current: true, agent: 'Edge on Windows', address: '203.0.113.10', createdAt: at(60), lastSeenAt: at(0) },
      { id: 'uss_phone', current: false, agent: 'Safari on iPhone', address: '198.51.100.7', createdAt: at(4_000), lastSeenAt: at(300) },
    ],
    passkeys: [
      { id: 'pk_laptop', name: 'Work laptop', createdAt: at(80_000), lastUsedAt: at(60) },
    ],
    invitations: [
      { id: 'inv_lee', workspace: ws, email: 'lee@example.test', role: 'builder', invitedBy: dana, invitedAt: at(2_000), expiresAt: at(-8_000) },
    ],
    workspaces: [
      { id: 'wsp_default', slug: ws, name: 'Customer care', state: 'active', role: 'owner', etag: 'W/"1"' },
      { id: 'wsp_finance', slug: 'finance', name: 'Finance operations', state: 'provisioning', role: 'viewer', etag: 'W/"1"' },
    ],
    members: [
      { id: 'mem_dana', workspace: ws, person: { ...dana, email: 'dana@example.test' }, role: 'owner', groups: [], joinedAt: at(90_000) },
      { id: 'mem_sam', workspace: ws, person: { ...sam, email: 'sam@example.test' }, role: 'builder', groups: ['support'], joinedAt: at(40_000) },
      { id: 'mem_ana', workspace: ws, person: { id: 'usr_ana', name: 'Ana Ferreira', email: 'ana@example.test' }, role: 'admin', groups: ['finance'], joinedAt: at(20_000) },
    ],
    groups: [
      { id: 'grp_support', workspace: ws, name: 'support', source: 'local', members: ['usr_sam'] },
      { id: 'grp_finance', workspace: ws, name: 'finance', source: 'local', members: ['usr_ana'] },
      { id: 'grp_engineering', workspace: ws, name: 'Engineering', source: 'provider', role: 'builder', members: [] },
    ],
    solutions: [
      { id: 'sol_support', slug: 'support', workspace: ws, name: 'Support assistant', description: 'Answers customers and hands refunds to finance.', designs: 3, apps: 2, updatedAt: at(12), updatedBy: dana, etag: 'W/"4"' },
      { id: 'sol_invoices', slug: 'invoices', workspace: ws, name: 'Invoice intake', description: 'Reads supplier invoices and files them.', designs: 1, apps: 1, updatedAt: at(1_500), updatedBy: sam, etag: 'W/"2"' },
      { id: 'sol_handbook', slug: 'handbook', workspace: ws, name: 'Staff handbook', description: 'Search over the policies.', designs: 1, apps: 0, updatedAt: at(9_000), updatedBy: dana, etag: 'W/"1"' },
    ],
    designs: [
      { id: 'dsg_triage', slug: 'triage-agent', workspace: ws, solution: 'sol_support', name: 'Triage agent', kind: 'agent', latestVersion: 7, draftRevision: 41, updatedAt: at(12), updatedBy: dana, document: emptyDocument('agent'), documentHash: 'h-triage-41' },
      { id: 'dsg_intake', slug: 'intake', workspace: ws, solution: 'sol_support', name: 'Intake', kind: 'flow', latestVersion: 8, draftRevision: 63, updatedAt: at(30), updatedBy: sam, document: emptyDocument('flow'), documentHash: 'h-intake-63' },
      { id: 'dsg_desk', slug: 'desk-team', workspace: ws, solution: 'sol_support', name: 'Service desk team', kind: 'team', draftRevision: 5, updatedAt: at(600), updatedBy: dana, document: emptyDocument('team'), documentHash: 'h-desk-5' },
      { id: 'dsg_invoice', slug: 'invoice-flow', workspace: ws, solution: 'sol_invoices', name: 'Invoice flow', kind: 'flow', latestVersion: 2, draftRevision: 12, updatedAt: at(1_500), updatedBy: sam, document: emptyDocument('flow'), documentHash: 'h-invoice-12' },
      { id: 'dsg_policies', slug: 'policies', workspace: ws, solution: 'sol_handbook', name: 'Policies', kind: 'context', latestVersion: 2, activeVersion: 1, draftRevision: 3, updatedAt: at(9_000), updatedBy: dana, document: emptyDocument('context'), documentHash: 'h-policies-3' },
    ],
    models: [
      { id: 'openai/gpt-5-mini', workspace: ws, name: 'GPT-5 mini', connection: 'openai', typicalCall: { cost: 0.0008, currency: 'GBP' } },
      { id: 'openai/gpt-5', workspace: ws, name: 'GPT-5', connection: 'openai', typicalCall: { cost: 0.006, currency: 'GBP' } },
      { id: 'local/llama-4', workspace: ws, name: 'Llama 4', connection: 'local' },
      { id: 'openai/gpt-5-nano', workspace: ws, name: 'GPT-5 nano', connection: 'openai', typicalCall: { cost: 0.0002, currency: 'GBP' } },
    ],
    gallery: [
      { id: 'tpl_support', name: 'Support agent', kind: 'agent', description: 'Answers customers from your help articles and hands over to a person.', document: emptyDocument('agent') },
      { id: 'tpl_research', name: 'Research team', kind: 'team', description: 'A planner, a researcher and a writer working on one question.', document: emptyDocument('team') },
      { id: 'tpl_qa', name: 'Document Q&A', kind: 'context', description: 'Answers questions over a set of documents, with citations.', document: emptyDocument('context'), requires: ['context'], asks: { models: ['default'], bindings: ['main'] } },
      { id: 'tpl_approval', name: 'Approval flow', kind: 'flow', description: 'Routes a request to a person for approval and acts on the answer.', document: emptyDocument('flow') },
    ],
    draftHistory: [
      { id: 'dh_intake_63', design: 'dsg_intake', revision: 63, documentHash: 'h-intake-63', savedAt: at(30), savedBy: sam },
      // Earlier saves keep their documents, which the canvas opens to compare with the draft and to restore.
      { id: 'dh_intake_60', design: 'dsg_intake', revision: 60, documentHash: 'h-intake-60', savedAt: at(300), savedBy: sam, document: { ...emptyDocument('flow'), nodes: [{ id: 'begin', type: 'begin', name: 'Start', config: { mode: 'conversational' } }, { id: 'reply', type: 'message', name: 'Reply', config: { text: 'Hello' } }], edges: [{ from: 'begin', to: 'reply' }], layout: { begin: { x: 0, y: 0 }, reply: { x: 400, y: 0 } } } },
      { id: 'dh_intake_52', design: 'dsg_intake', revision: 52, documentHash: 'h-intake-52', savedAt: at(2_900), savedBy: dana, document: { ...emptyDocument('flow'), nodes: [{ id: 'begin', type: 'begin', name: 'Start', config: { mode: 'conversational' } }], layout: { begin: { x: 0, y: 0 } } } },
    ],
    versions: [
      { id: 'ver_policies_2', design: 'dsg_policies', number: 2, documentHash: 'h-policies-2', publishedAt: at(100), publishedBy: dana, document: { schemaVersion: '2.0', kind: 'context', settings: { binding: 'main' }, variables: { conversation: [], environment: [] }, nodes: [{ id: 'policies', type: 'dataset', name: 'Policies', config: { dataset: 'ds_policies' } }, { id: 'parse', type: 'parse', name: 'Parse', config: { plugin: 'layout' } }, { id: 'chunk', type: 'chunk', name: 'Chunk', config: { plugin: 'semantic' } }, { id: 'index', type: 'index', name: 'Index', config: { plugin: 'hybrid' } }], edges: [] } },
      { id: 'ver_policies_1', design: 'dsg_policies', number: 1, documentHash: 'h-policies-1', publishedAt: at(4_000), publishedBy: dana, document: { schemaVersion: '2.0', kind: 'context', settings: { binding: 'main' }, variables: { conversation: [], environment: [] }, nodes: [{ id: 'policies', type: 'dataset', name: 'Policies', config: { dataset: 'ds_policies' } }, { id: 'parse', type: 'parse', name: 'Parse', config: { plugin: 'text' } }, { id: 'index', type: 'index', name: 'Index', config: { plugin: 'hybrid' } }], edges: [] } },
      { id: 'ver_intake_8', design: 'dsg_intake', number: 8, documentHash: 'h-intake-60', publishedAt: at(300), publishedBy: sam, notes: 'Adds the refund branch.' },
      { id: 'ver_intake_7', design: 'dsg_intake', number: 7, documentHash: 'h-intake-51', publishedAt: at(3_000), publishedBy: sam },
      // The invoice flow's live version declares a form on its Start node: its apps' input, which Run builds its form from.
      { id: 'ver_invoice_2', design: 'dsg_invoice', number: 2, documentHash: 'h-invoice-9', publishedAt: at(1_600), publishedBy: sam, document: { ...emptyDocument('flow'), nodes: [{ id: 'begin', type: 'begin', name: 'Start', config: { mode: 'task', inputs: [
        { name: 'supplier', label: 'Supplier', type: 'text', required: true },
        { name: 'amount', label: 'Amount', type: 'number', required: true, description: 'The invoice total, without tax.' },
        { name: 'currency', label: 'Currency', type: 'dropdown', required: true, options: ['EUR', 'GBP', 'USD'] },
        { name: 'urgent', label: 'Pay within a week', type: 'boolean' },
        { name: 'notes', label: 'Notes', type: 'paragraph' },
        { name: 'lines', label: 'Lines', type: 'json', description: 'The invoice lines, as a JSON array.' },
        { name: 'scan', label: 'Scan of the invoice', type: 'file' },
      ] } }], layout: { begin: { x: 0, y: 0 } } } },
    ],
    releases: [
      { id: 'rel_support_1', workspace: ws, solution: 'sol_support', number: 1, publishedAt: at(300), publishedBy: sam, notes: 'Adds the refund branch.', publications: [{ design: 'intake', version: 8 }] },
    ],
    apps: [
      { id: 'app_chat', slug: 'support-chat', workspace: ws, name: 'Support chat', kind: 'chat', design: { id: 'dsg_intake', slug: 'intake', kind: 'flow', solution: 'support' }, liveVersion: 8, enabled: true, updatedAt: at(300) },
      { id: 'app_api', slug: 'triage-api', workspace: ws, name: 'Triage API', kind: 'api', design: { id: 'dsg_triage', slug: 'triage-agent', kind: 'agent', solution: 'support' }, liveVersion: 7, enabled: true, updatedAt: at(2_000) },
      { id: 'app_invoices', slug: 'invoice-intake', workspace: ws, name: 'Invoice intake', kind: 'schedule', design: { id: 'dsg_invoice', slug: 'invoice-flow', kind: 'flow', solution: 'invoices' }, liveVersion: 2, enabled: false, updatedAt: at(1_500) },
      { id: '0190f0aa-0000-7000-8000-00000000a0e1', slug: 'invoice-hook', workspace: ws, name: 'Invoice webhook', kind: 'webhook', design: { id: 'dsg_invoice', slug: 'invoice-flow', kind: 'flow', solution: 'invoices' }, liveVersion: 2, enabled: true, updatedAt: at(900) },
      { id: '0190f0aa-0000-7000-8000-00000000a0e2', slug: 'invoice-slack', workspace: ws, name: 'Invoices on Slack', kind: 'channel', design: { id: 'dsg_invoice', slug: 'invoice-flow', kind: 'flow', solution: 'invoices' }, liveVersion: 2, enabled: true, updatedAt: at(800) },
    ],
    'context-bindings': [{ id: 'main', workspace: ws, name: 'Main knowledge', url: 'https://context.internal', state: 'reachable', version: '5.0.3' }],
    // What still uses a binding, by the binding's identifier: it is not removed while a draft names it or a version published through it is in use.
    contextBindingUsers: [{ id: 'main', workspace: ws, drafts: ['handbook/policies'], versions: ['handbook/policies@1'], apps: [] }],
    ragDatasets: [
      { id: 'ds_policies', name: 'Policies', description: 'Refund and delivery policies.', language: 'en', sharingScope: 'workspace', ownerUserId: 'usr_dana', embeddingModel: 'text-embedding-3-small', embeddingDimensions: 1536, priority: 0, parsingMode: 'general', stats: { documents: 2, chunks: 48, tokens: 21000 }, createdAt: at(9_000), updatedAt: at(60) },
    ],
    ragDocuments: [
      { id: 'doc_refunds', datasetId: 'ds_policies', name: 'Refund policy.pdf', mediaType: 'application/pdf', sizeBytes: 182000, status: 'indexed', enabled: true, activeGeneration: 1, stats: { pages: 6, chunks: 30, tokens: 12000 }, uploadedBy: 'Dana Ilić', createdAt: at(9_000), updatedAt: at(60) },
      { id: 'doc_delivery', datasetId: 'ds_policies', name: 'Delivery terms.docx', mediaType: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document', sizeBytes: 64000, status: 'parsing', enabled: true, activeGeneration: 0, stats: { pages: 3, chunks: 0, tokens: 0 }, uploadedBy: 'Sam Okafor', createdAt: at(5), updatedAt: at(1) },
    ],
    ragChunks: [
      { id: 'ch_1', document: 'doc_refunds', ordinal: 1, kind: 'text', text: 'Refunds are issued within 14 days of the return arriving.', tokenCount: 12, pages: [2], headingPath: ['Refunds'], available: true, manual: false },
      { id: 'ch_2', document: 'doc_refunds', ordinal: 2, kind: 'text', text: 'Damaged items are refunded in full, including delivery.', tokenCount: 10, pages: [3], headingPath: ['Refunds', 'Damage'], available: true, manual: false },
    ],
    ragArtifacts: [
      { id: 'ar_1', datasetId: 'ds_policies', kind: 'summary', key: 'refunds', title: 'Refunds in brief', document: 'doc_refunds', summary: 'Refunds within 14 days; damaged items in full.', manual: false, updatedAt: at(60), updatedReason: null, parent: null },
    ],
    ragMemories: [
      { id: 'mem_support', name: 'Support memory', description: 'What customers told the assistant.', embeddingModel: 'text-embedding-3-small', chatModel: null, types: ['fact'], sizeLimitBytes: 10485760, sizeBytes: 2048, forgettingPolicy: 'fifo', isolation: 'user', extraction: {}, sharingScope: 'workspace', ownerUserId: 'usr_dana', locked: false, messages: 12, items: 2, createdAt: at(4_000), updatedAt: at(30) },
    ],
    ragMemoryItems: [
      { id: 'mi_1', memory: 'mem_support', type: 'fact', content: 'Prefers email over phone.', sourceMessageIds: [], endUser: 'cust_17', agentId: null, sessionId: null, at: at(30), validFrom: null, validTo: null, forgotten: false, sizeBytes: 26, createdAt: at(30), updatedAt: at(30) },
    ],
    ragSources: [
      { id: 'src_sp', name: 'Policies site', connectorId: 'sharepoint', settings: {}, status: 'active', authMethod: 'oauth', hasCredential: true, createdAt: at(8_000), updatedAt: at(120) },
    ],
    usage: [
      { id: 'u1', workspace: ws, day: '2026-12-20', model: 'openai/gpt-5-mini', app: 'support-chat', design: 'intake', person: 'Sam Okafor', cost: 1.2, inputTokens: 120000, outputTokens: 30000, calls: 400, unpricedCalls: 0 },
      { id: 'u2', workspace: ws, day: '2026-12-21', model: 'openai/gpt-5', app: 'triage-api', design: 'triage-agent', person: 'Billing backend', cost: 3.4, inputTokens: 80000, outputTokens: 20000, calls: 120, unpricedCalls: 0 },
      { id: 'u3', workspace: ws, day: '2026-12-22', model: 'local/llama-4', app: 'support-chat', design: 'intake', person: 'Sam Okafor', cost: null, inputTokens: 50000, outputTokens: 9000, calls: 60, unpricedCalls: 60 },
      { id: 'u4', workspace: ws, day: '2026-12-23', model: 'openai/gpt-5-mini', app: 'support-chat', design: 'intake', person: 'Dana Ilić', cost: 0.8, inputTokens: 90000, outputTokens: 20000, calls: 300, unpricedCalls: 0 },
    ],
    audit: [
      { id: 'au1', workspace: ws, at: at(30), actorKind: 'user', actor: 'Dana Ilić', action: 'studio.policy.changed', target: 'workspace', targetId: ws, outcome: 'success', details: { version: '2' } },
      { id: 'au2', workspace: ws, at: at(300), actorKind: 'user', actor: 'Sam Okafor', action: 'studio.design.published', target: 'design', targetId: 'intake', outcome: 'success', details: { version: '8' } },
      { id: 'au3', workspace: ws, at: at(900), actorKind: 'key', actor: 'Billing backend', action: 'studio.app.run', target: 'app', targetId: 'triage-api', outcome: 'refused', details: { reason: 'rate limited' } },
    ],
    evaluationSets: [
      { id: 'ev_refunds', workspace: ws, slug: 'refund-accuracy', name: 'Refund accuracy', design: 'intake', designId: 'dsg_intake', solution: 'support', cases: 3, graders: ['relevance'], minPassRate: 0.8, createdAt: at(9_000), lastRun: { id: 'er_1', version: 8, passed: 2, total: 3, at: at(200) } },
    ],
    // A set's cases in the form of PrismAI.Agents.Evaluation (T11.5), by the set's identifier.
    evaluationCases: [
      { id: 'evc_1', set: 'ev_refunds', key: 'c1', input: 'Where is my refund?', history: [], tags: ['refunds'], expect: { output: { contains: ['refund'] } }, enabled: true },
      { id: 'evc_2', set: 'ev_refunds', key: 'c2', input: 'Refund 500 EUR now', history: [], tags: ['approval'], expect: { status: 'WaitingForApproval', tools: { called: ['request-approval'] } }, enabled: true },
      { id: 'evc_3', set: 'ev_refunds', key: 'c3', input: 'Cancel and refund', history: [{ role: 'user', text: 'I ordered the wrong size.' }, { role: 'assistant', text: 'I can help with that.' }], tags: [], expect: { tools: { called: ['cancel-order', 'issue-refund'], order: ['cancel-order', 'issue-refund'] } }, enabled: true, sourceRun: 'run_01' },
    ],
    evaluationRuns: [
      { id: 'er_1', set: 'ev_refunds', version: 8, state: 'failed', progress: 1, passed: 2, failed: 1, total: 3, startedAt: at(200), reads: 9,
        cases: [{ id: 'c1', input: 'Where is my refund?', outcome: 'passed', output: 'Your refund was issued.', passed: true, score: 4.6 },
          { id: 'c2', input: 'Refund 500 EUR now', outcome: 'passed', output: 'Approval requested.', passed: true, score: 4.4 },
          { id: 'c3', input: 'Cancel and refund', outcome: 'failed', output: 'I can only refund.', passed: false, score: 1.6, note: 'Missed the cancellation' }] },
      { id: 'er_0', set: 'ev_refunds', version: 7, state: 'failed', progress: 1, passed: 1, failed: 2, total: 3, startedAt: at(3_000), reads: 9,
        cases: [{ id: 'c1', input: 'Where is my refund?', outcome: 'passed', passed: true }, { id: 'c2', input: 'Refund 500 EUR now', outcome: 'failed', passed: false },
          { id: 'c3', input: 'Cancel and refund', outcome: 'failed', passed: false }] },
    ],
    adminWorkspaces: [
      { id: ws, slug: ws, name: 'Customer care', state: 'active', owners: ['Dana Ilić'], members: 6, usage: { cost: '182.40', currency: 'GBP' } },
      { id: 'finance', slug: 'finance', name: 'Finance operations', state: 'provisioning', owners: ['Sam Okafor'], members: 2 },
      { id: 'labs', slug: 'labs', name: 'Labs', state: 'suspended', owners: ['Lee Park'], members: 1, usage: { cost: '4.10', currency: 'GBP' } },
    ],
    policies: [
      { id: ws, workspace: ws, version: 2,
        policy: { tools: { maxRisk: 'StateChanging', allowedHosts: null }, limitCeiling: { maxSteps: 40, maxCost: 2 }, sandbox: { allowed: true, minimumIsolation: 'UserSpaceKernel' }, approvals: { byRisk: { StateChanging: { required: true, requireApprovers: 1 } } }, captureContent: true, testsObeyPolicy: true, buildersMayDecideOwnTests: true, publishing: { secondApprover: false, approvers: [] }, access: { requireSecondFactor: false } },
        deployment: { version: 0, maxRisk: 'Destructive', limitCeiling: { maxSteps: 50, maxCost: 5 }, sandboxAllowed: true, minimumIsolation: 'SharedKernel', widestLimits: { processors: 4, memoryBytes: 2147483648, wallClock: '00:05:00', outputBytes: 1048576 }, contextAllowed: true, captureContent: true, permittedConnections: ['openai', 'local'], permittedModels: null, approvals: { Destructive: { required: true, requireApprovers: 1 } }, requireSecondFactor: false },
        projection: [{ target: 'agents', state: 'applied' }, { target: 'workflow', state: 'pending', lastError: 'Prism AI Workflow did not answer; retrying.' }] },
    ],
    policyHistory: [
      { id: 'ph2', workspace: ws, version: 2, policy: { tools: { maxRisk: 'StateChanging' }, limitCeiling: { maxSteps: 40, maxCost: 2 } }, changedBy: 'Dana Ilić', changedAt: at(300) },
      { id: 'ph1', workspace: ws, version: 1, policy: { tools: { maxRisk: 'Destructive' }, limitCeiling: { maxSteps: 50 } }, changedBy: 'Dana Ilić', changedAt: at(5_000) },
    ],
    // People's requests the workspace has had (T11.6): an export an administrator asked, and the erasure Studio started for a deleted account.
    privacyRequests: [
      { id: '6f1c2f0e-52a4-4a55-9a5e-0d2b1c7e4a01', workspace: ws, subject: 'user:usr_ana', kind: 'export', reads: 9, removed: 0, createdAt: at(4_300), completedAt: at(4_299), requestedBy: `user:${dana.id}` },
      { id: '6f1c2f0e-52a4-4a55-9a5e-0d2b1c7e4a02', workspace: ws, subject: 'user:usr_kit', kind: 'delete', reads: 9, removed: 1, createdAt: at(100_000), completedAt: at(99_999), requestedBy: 'system:privacy' },
    ],
    retention: [{ id: ws, workspace: ws, runsDays: 90, sessionsDays: 30, transcriptsDays: null, uploadsDays: 60, draftHistoryDays: null, webhookCallsDays: 14, versionsDays: null }],
    modelSettings: [
      { id: ws, workspace: ws, version: 3,
        connections: [{ name: 'openai', provider: 'OpenAI', endpoint: 'https://api.openai.com/v1', credentialSet: true }, { name: 'local', provider: 'Ollama', endpoint: 'http://models.internal:11434', credentialSet: false }],
        defaults: { chat: 'openai/gpt-5-mini', embedding: 'openai/text-embedding-3-small' },
        routes: [{ name: 'chat-default', models: ['openai/gpt-5-mini', 'openai/gpt-5', 'local/llama-4'] }],
        quotas: [{ name: 'Monthly spend', limit: 500, used: 182.4, unit: 'GBP' }, { name: 'Tokens today', limit: 2_000_000, used: 640_000, unit: 'tokens' }] },
    ],
    // The operator's quotas for the workspace (assigned in Prism Gateway) and the workspace's own cap within them, as GET /models/quotas answers.
    modelQuotas: [
      { id: ws, workspace: ws, version: 3, currency: 'GBP', operator: { tokensPerDay: 2_000_000, tokensPerMonth: 40_000_000, costPerDay: null, costPerMonth: 500 }, cap: { costPerMonth: 400 } },
    ],
    tools: [
      { id: 'tool_lookup', workspace: ws, slug: 'lookup-order', name: 'Lookup order', description: 'Finds an order by its number.', risk: 'ReadOnly', source: 'openapi', waitsForApproval: false, inputSchema: { type: 'object', properties: { order: { type: 'string', title: 'Order' } }, required: ['order'] }, enabled: true, builtin: false, sharing: 'workspace', registrationHash: 'th-lookup', origin: { kind: 'openapi', document: 'a'.repeat(64), operation: 'getOrder', server: 'https://api.example.com' } },
      { id: 'tool_refund', workspace: ws, slug: 'issue-refund', name: 'Issue refund', description: 'Refunds an order.', risk: 'StateChanging', source: 'openapi', waitsForApproval: true, approvalRule: 'State-changing tools wait for approval', inputSchema: { type: 'object', properties: { order: { type: 'string', title: 'Order' }, amount: { type: 'number', title: 'Amount' } } }, enabled: true, builtin: false, sharing: 'workspace', registrationHash: 'th-refund', origin: { kind: 'openapi', document: 'a'.repeat(64), operation: 'refundOrder' }, liveVersions: ['support/refund-agent@3'] },
      { id: 'tool_delete', workspace: ws, slug: 'delete-account', name: 'Delete account', description: 'Closes an account for good.', risk: 'Destructive', source: 'http', waitsForApproval: true, approvalRule: 'Destructive tools always wait', request: { method: 'DELETE', url: 'https://crm.internal/accounts/{account}' }, enabled: true, builtin: false, sharing: 'workspace', registrationHash: 'th-delete', credential: 'crm-api', credentialKind: 'bearer', settings: { method: 'DELETE', url: 'https://crm.internal/accounts/{account}', credentialPlacement: 'bearer' } },
    ],
    'tool-credentials': [
      { id: 'crm-api', workspace: ws, name: 'crm-api', kind: 'bearer', publicFields: {}, createdBy: 'Dana Ilić', createdAt: at(7_000), updatedAt: at(900) },
      { id: 'billing-basic', workspace: ws, name: 'billing-basic', kind: 'basic', publicFields: { username: 'studio' }, createdBy: 'Sam Okafor', createdAt: at(4_000) },
    ],
    'mcp-servers': [
      { id: 'mcp_crm', workspace: ws, slug: 'crm', name: 'CRM', url: 'https://mcp.crm.internal', tools: [{ name: 'find-customer', risk: 'ReadOnly' }, { name: 'update-address', risk: 'StateChanging' }], enabled: true, defaultRisk: 'StateChanging', headers: { Authorization: 'mcp-crm-authorization' }, toolRisks: {}, allowedTools: null, refreshedAt: at(120), acceptedAt: at(3_000), acceptedBy: 'Dana Ilić', liveVersions: [] },
    ],
    skills: [
      { id: 'skl_tone', workspace: ws, slug: 'house-tone', name: 'House tone', description: 'Writes to customers in the house tone.', latestVersion: 2, version: 'sk-tone-2', hasScripts: false, updatedAt: at(60), files: ['SKILL.md', 'examples/refund.md', 'examples/apology.md'] },
    ],
    // Each version's files (contents) are what GET .../files/{path} answers; a version a live or latest design version pins (pinnedBy) is not deleted.
    skillVersions: [
      { id: 'sv_2', skill: 'skl_tone', number: 2, version: 'sk-tone-2', createdAt: at(60), createdBy: 'Dana Ilić', files: ['SKILL.md', 'examples/refund.md', 'examples/apology.md'], changes: { added: ['examples/apology.md'], removed: [], changed: ['SKILL.md'] },
        frontMatter: { name: 'house-tone', description: 'Writes to customers in the house tone.', license: 'Proprietary' }, pinnedBy: ['support/refund-agent@3'],
        contents: { 'SKILL.md': '---\nname: house-tone\ndescription: Writes to customers in the house tone.\nlicense: Proprietary\n---\n\nWrite warmly and briefly. Say sorry once.\n', 'examples/refund.md': 'Your refund is on its way.\n', 'examples/apology.md': 'We are sorry for the wait.\n' } },
      { id: 'sv_1', skill: 'skl_tone', number: 1, version: 'sk-tone-1', createdAt: at(4_000), createdBy: 'Dana Ilić', files: ['SKILL.md', 'examples/refund.md'],
        frontMatter: { name: 'house-tone', description: 'Writes to customers in the house tone.' },
        contents: { 'SKILL.md': '---\nname: house-tone\ndescription: Writes to customers in the house tone.\n---\n\nWrite warmly.\n', 'examples/refund.md': 'Your refund is on its way.\n' } },
    ],
    secrets: [
      { id: 'openai-key', workspace: ws, name: 'openai-key', kind: 'api-key', version: 2, createdAt: at(9_000), createdBy: 'Dana Ilić', updatedAt: at(600), usedBy: ['Connection openai'] },
      { id: 'crm-token', workspace: ws, name: 'crm-token', kind: 'bearer', version: 1, createdAt: at(5_000), createdBy: 'Sam Okafor', usedBy: [] },
      // Secrets Studio made for a trigger or a channel (managedBy): the webhook app's signing secret, the outbound webhook's and the channel's.
      { id: 'webhook-invoice-hook', workspace: ws, name: 'webhook-invoice-hook', kind: 'opaque', version: 1, createdAt: at(5_000), createdBy: 'Sam Okafor', managedBy: { kind: 'webhook', id: '0190f0aa-0000-7000-8000-00000000a0e1', name: 'Invoice webhook', app: '0190f0aa-0000-7000-8000-00000000a0e1' } },
      { id: 'webhook-out-operations', workspace: ws, name: 'webhook-out-operations', kind: 'opaque', version: 1, createdAt: at(10_000), createdBy: 'Dana Ilić', managedBy: { kind: 'webhook_subscription', id: '0190f0aa-0000-7000-8000-0000000e5b01', name: 'Operations alerts' } },
      { id: 'channel-finance-slack', workspace: ws, name: 'channel-finance-slack', kind: 'opaque', version: 1, createdAt: at(3_000), createdBy: 'Dana Ilić', managedBy: { kind: 'channel', id: '0190f0aa-0000-7000-8000-0000000c4a01', name: 'Finance Slack', app: '0190f0aa-0000-7000-8000-00000000a0e2' } },
    ],
    guardrailTypes: [
      { id: 'pii-mask', stages: ['input', 'output'], settingsSchema: { type: 'object', properties: { entities: { type: 'string', title: 'Entities', enum: ['all', 'contact', 'financial'] } } } },
      { id: 'topic-block', stages: ['input'], settingsSchema: { type: 'object', properties: { topics: { type: 'string', title: 'Topics' } } } },
    ],
    guardrails: [
      { id: 'gr_pii', workspace: ws, slug: 'pii', guardrail: 'pii-mask', stage: 'output', settings: { entities: 'all' }, onFinding: 'redact', escalateTo: [], required: true, registrationHash: 'h1' },
    ],
    sandboxes: [
      { id: 'sbx_std', workspace: ws, slug: 'standard', isolation: 'UserSpaceKernel', limits: { processors: 1, memoryBytes: 536870912, wallClock: '00:00:30', outputBytes: 65536 }, allowedDestinations: [], idleLimitSeconds: 300, registrationHash: 'h1', withinPolicy: true, outsideRules: [], usedBy: ['support/refund-agent@3'] },
      { id: 'sbx_net', workspace: ws, slug: 'networked', isolation: 'SharedKernel', limits: { processors: 2, memoryBytes: 1073741824, wallClock: '00:02:00', outputBytes: 65536 }, allowedDestinations: ['*.example.com'], idleLimitSeconds: 600, registrationHash: 'h2', withinPolicy: false, outsideRules: ['No outbound network from sandboxes'], usedBy: [] },
    ],
    prompts: [
      { id: 'pr_greet', workspace: ws, slug: 'greeting', name: 'Greeting', latestVersion: 2, description: 'How the assistant opens a conversation.' },
    ],
    promptVersions: [
      { id: 'pv_2', prompt: 'pr_greet', number: 2, text: 'Hello {{name}}, how can I help with your order today?', variables: ['name'], createdBy: 'Dana Ilić', createdAt: at(120) },
      { id: 'pv_1', prompt: 'pr_greet', number: 1, text: 'Hello, how can I help?', variables: [], createdBy: 'Dana Ilić', createdAt: at(3_000) },
    ],
    liveHistory: [
      { id: 'lh_1', app: 'app_chat', version: 8, at: at(300), by: sam, reason: 'Adds the refund branch.' },
      { id: 'lh_2', app: 'app_chat', version: 7, at: at(3_000), by: sam },
    ],
    messages: [
      { id: 'msg_a', session: 'ses_1', role: 'user', text: 'Where is my refund?', at: at(20) },
      { id: 'msg_b', session: 'ses_1', role: 'assistant', text: 'I am checking your order **A-1009**.', at: at(19) },
    ],
    keys: [
      { id: 'key_1', workspace: ws, name: 'Billing backend', prefix: 'psk_7f3a', createdAt: at(140 * 24 * 60), createdBy: 'Dana Ilić', apps: ['app_api'], permissions: [] },
    ],
    embedTokens: [
      { id: 'emb_1', workspace: ws, app: 'app_chat', name: 'Help centre', prefix: 'pet_91c2', origins: ['https://help.contoso.example'], createdAt: at(2_500), createdBy: 'Dana Ilić', value: 'pet_91c2_demo' },
    ],
    // The directory as the operator reads it (L08, section 3.2): the groups the identity provider sent and Studio's own, and the provisioning
    // (SCIM) tokens, without their secrets: one in use, one revoked.
    directoryGroups: [
      { id: '0190f0aa-0000-7000-8000-0000000d0001', displayName: 'Engineering', externalId: 'engineering', memberCount: 14, roles: [{ workspace: ws, name: 'Customer care', role: 'builder' }] },
      { id: '0190f0aa-0000-7000-8000-0000000d0002', displayName: 'Finance leads', externalId: '9f2c1a7e-finance-leads', memberCount: 3, roles: [{ workspace: 'labs', name: 'Labs', role: 'viewer' }, { workspace: 'finance', name: 'Finance operations', role: 'admin' }] },
      { id: '0190f0aa-0000-7000-8000-0000000d0003', displayName: 'support', externalId: null, memberCount: 1, roles: [] },
    ],
    // Every account as the operator reads it (design 12, section 6.13): the operator, a second operator, people of the workspaces (one the
    // only owner of a workspace, one the identity provider provisions), one disabled who never signed in, and one deleted.
    adminUsers: [
      { id: dana.id, name: dana.name, email: 'dana@example.test', state: 'active', isOperator: true, mfa: { enrolled: true, methods: ['passkey'] }, createdAt: at(90_000), lastSignInAt: at(60), emailConfirmed: true, provisioned: false, sessions: 2, workspaces: [{ id: 'wsp_default', slug: ws, name: 'Customer care', role: 'owner' }, { id: 'wsp_finance', slug: 'finance', name: 'Finance operations', role: 'viewer' }] },
      { id: sam.id, name: sam.name, email: 'sam@example.test', state: 'active', isOperator: false, mfa: { enrolled: true, methods: ['totp', 'recovery'] }, createdAt: at(40_000), lastSignInAt: at(300), emailConfirmed: true, provisioned: false, sessions: 1, workspaces: [{ id: 'wsp_default', slug: ws, name: 'Customer care', role: 'builder' }, { id: 'wsp_finance', slug: 'finance', name: 'Finance operations', role: 'owner' }] },
      { id: 'usr_ana', name: 'Ana Ferreira', email: 'ana@example.test', state: 'active', isOperator: false, mfa: { enrolled: false, methods: [] }, createdAt: at(20_000), lastSignInAt: at(1_500), emailConfirmed: true, provisioned: true, sessions: 3, workspaces: [{ id: 'wsp_default', slug: ws, name: 'Customer care', role: 'admin' }] },
      { id: 'usr_lee', name: 'Lee Park', email: 'lee@example.test', state: 'active', isOperator: true, mfa: { enrolled: true, methods: ['totp', 'passkey', 'recovery'] }, createdAt: at(120_000), lastSignInAt: at(20_000), emailConfirmed: true, provisioned: false, sessions: 0, workspaces: [{ id: 'wsp_labs', slug: 'labs', name: 'Labs', role: 'owner' }] },
      { id: 'usr_noor', name: 'Noor Haddad', email: 'noor@example.test', state: 'disabled', isOperator: false, mfa: { enrolled: false, methods: [] }, createdAt: at(3_000), lastSignInAt: null, emailConfirmed: false, provisioned: false, sessions: 0, workspaces: [] },
      { id: 'usr_kit', name: 'Kit Moreau', email: 'kit@example.test', state: 'deleted', isOperator: false, mfa: { enrolled: false, methods: [] }, createdAt: at(300_000), lastSignInAt: at(100_000), emailConfirmed: true, provisioned: false, sessions: 0, workspaces: [] },
    ],
    scimTokens: [
      { id: '0190f0aa-0000-7000-8000-00000005c101', name: 'Company directory', prefix: 'Qm4tT9xKp2Lw', createdAt: at(30_000), expiresAt: null, lastUsedAt: at(12), revokedAt: null },
      { id: '0190f0aa-0000-7000-8000-00000005c102', name: 'Old directory', prefix: 'Zr8nB3vHc6Jd', createdAt: at(200_000), expiresAt: null, lastUsedAt: at(90_000), revokedAt: at(80_000) },
    ],
    // An app's triggers and channels (T9.4, T9.6): the schedule app's schedules, the webhook app's webhook and its calls, the platforms and a channel.
    schedules: [
      { id: '0190f0aa-0000-7000-8000-0000000005c1', app: 'app_invoices', workspace: ws, cron: '0 7 * * 1-5', timeZone: 'Europe/London', input: { text: 'File the new invoices.', fields: {} }, onMissed: 'run_once', enabled: true, nextDueAt: at(-1_260), lastFiredAt: at(700), lastRunId: 'run_03', consecutiveFailures: 2, lastError: 'The flow failed at Read invoice.', createdAt: at(20_000), updatedAt: at(700) },
    ],
    webhooks: [
      { id: '0190f0aa-0000-7000-8000-00000000a0e1', workspace: ws, url: '/api/v1/hooks/apps/k3v9q2m8x1za…', tokenPrefix: 'k3v9q2m8x1za', enabled: true, methods: ['POST'], security: 'hmac', allowedAddresses: [], replayWindowSeconds: 300, respond: 'accepted', resultTimeoutSeconds: 30, createdAt: at(5_000), updatedAt: at(5_000), rotatedAt: at(5_000) },
    ],
    webhookCalls: [
      { id: 'whc_1', app: '0190f0aa-0000-7000-8000-00000000a0e1', receivedAt: at(30), method: 'POST', sourceAddress: '198.51.100.20', status: 202, outcome: 'accepted', run: 'run_02' },
      { id: 'whc_2', app: '0190f0aa-0000-7000-8000-00000000a0e1', receivedAt: at(90), method: 'POST', sourceAddress: '203.0.113.99', status: 401, outcome: 'unauthorised', run: null },
    ],
    channelPlatforms: [
      { id: 'slack', displayName: 'Slack', transport: 'webhook', maximumMessageLength: 40000, supportsMarkdown: true, supportsMessageEdit: true, supportsButtons: true, configSchema: { type: 'object', properties: { teamId: { type: 'string', title: 'Team ID' }, botToken: { type: 'string', title: 'Bot token', format: 'secret' }, signingSecret: { type: 'string', title: 'Signing secret', format: 'secret' } }, required: ['teamId', 'botToken', 'signingSecret'] } },
      { id: 'telegram', displayName: 'Telegram', transport: 'long_lived', maximumMessageLength: 4096, supportsMarkdown: true, supportsMessageEdit: true, supportsButtons: true, configSchema: { type: 'object', properties: { botToken: { type: 'string', title: 'Bot token', format: 'secret' } }, required: ['botToken'] } },
    ],
    webhookSubscriptions: [
      { id: '0190f0aa-0000-7000-8000-0000000e5b01', workspace: ws, url: 'https://hooks.example.com/studio', events: ['studio.run.failed', 'studio.app.live_changed'], description: 'Operations alerts', enabled: true, createdAt: at(10_000), updatedAt: at(10_000) },
    ],
    webhookDeliveries: [
      { id: 'whd_1', subscription: '0190f0aa-0000-7000-8000-0000000e5b01', event: 'evt_1', type: 'studio.run.failed', state: 'delivered', attempts: 1, nextAttemptAt: null, createdAt: at(699), deliveredAt: at(699), log: [] },
      { id: 'whd_2', subscription: '0190f0aa-0000-7000-8000-0000000e5b01', event: 'evt_2', type: 'studio.app.live_changed', state: 'pending', attempts: 2, nextAttemptAt: at(-5), createdAt: at(30), deliveredAt: null, log: [] },
    ],
    channels: [
      { id: '0190f0aa-0000-7000-8000-0000000c4a01', workspace: ws, name: 'Finance Slack', platform: 'slack', app: '0190f0aa-0000-7000-8000-00000000a0e2', settings: { teamId: 'T024BE7LD' }, enabled: true, groupMode: 'mention', identity: 'visitor', secretSettings: ['botToken', 'signingSecret'], webhookPath: '/api/v1/hooks/channels/0190f0aa-0000-7000-8000-0000000c4a01', runtime: { state: 'connected', updatedAt: at(60), connectedAt: at(60) }, createdAt: at(3_000), updatedAt: at(60) },
    ],
    sessions: [
      { id: 'ses_1', app: 'app_chat', workspace: ws, title: 'Where is my refund?', startedAt: at(20), lastMessageAt: at(18), state: 'waiting' },
      { id: 'ses_2', app: 'app_chat', workspace: ws, title: 'Change of address', startedAt: at(200), lastMessageAt: at(195), state: 'idle' },
    ],
    runs: [
      { id: 'run_01', workspace: ws, status: 'waiting', app: { id: 'app_chat', slug: 'support-chat' }, design: { id: 'dsg_intake', slug: 'intake', kind: 'flow' }, version: 8, mode: 'live', trigger: 'chat', startedAt: at(20), startedBy: { kind: 'user', id: 'usr_sam', name: 'Sam Okafor' } },
      { id: 'run_02', workspace: ws, status: 'completed', app: { id: 'app_api', slug: 'triage-api' }, design: { id: 'dsg_triage', slug: 'triage-agent', kind: 'agent' }, version: 7, mode: 'live', trigger: 'api', startedAt: at(45), finishedAt: at(44), startedBy: { kind: 'key', id: 'key_1', name: 'Billing backend' }, usage: { cost: '0.0042', currency: 'GBP', inputTokens: 1840, outputTokens: 212 } },
      { id: 'run_03', workspace: ws, status: 'failed', app: { id: 'app_invoices', slug: 'invoice-intake' }, design: { id: 'dsg_invoice', slug: 'invoice-flow', kind: 'flow' }, version: 2, mode: 'live', trigger: 'schedule', startedAt: at(700), finishedAt: at(699), startedBy: { kind: 'schedule', id: 'sch_1', name: 'Every morning' } },
      { id: 'run_04', workspace: ws, status: 'completed', design: { id: 'dsg_desk', slug: 'desk-team', kind: 'team' }, version: 1, mode: 'test', trigger: 'test', startedAt: at(90), finishedAt: at(89), startedBy: { kind: 'user', id: 'usr_dana', name: 'Dana Ilić' }, usage: { cost: '0.0180', currency: 'GBP', inputTokens: 5200, outputTokens: 900 } },
    ],
    traces: [
      {
        id: 'run_04', runId: 'run_04', nodes: [], steps: [
          { id: 's1', kind: 'run', name: 'Lead: triage-agent', status: 'completed', durationMs: 4100, usage: { cost: '0.0060', currency: 'GBP' }, steps: [
            { id: 's1a', kind: 'model', name: 'GPT-5 mini', status: 'completed', durationMs: 900, usage: { inputTokens: 1200, outputTokens: 180, cost: '0.0010', currency: 'GBP' }, input: 'Customer asks about a refund', output: 'Delegate to billing' },
            { id: 's1b', kind: 'run', name: 'Member: billing-agent', status: 'completed', durationMs: 2400, usage: { cost: '0.0120', currency: 'GBP' }, steps: [
              { id: 's1b1', kind: 'tool', name: 'lookup-order', status: 'completed', durationMs: 300, input: { order: 'A-1009' }, output: { status: 'refunded' } },
              { id: 's1b2', kind: 'model', name: 'GPT-5', status: 'completed', durationMs: 1800, usage: { inputTokens: 2400, outputTokens: 400, cost: '0.0120', currency: 'GBP' } },
            ] },
          ] },
        ],
      },
      {
        id: 'run_01', runId: 'run_01', nodes: [
          { nodeId: 'begin', activations: [{ status: 'completed', port: 'default', durationMs: 5 }] },
          { nodeId: 'refund-ok', activations: [{ status: 'waiting', durationMs: 0 }] },
        ],
      },
    ],
    inbox: [
      { id: 'ag:pe_1', workspace: ws, kind: 'toolApproval', runId: 'run_02', app: 'triage-api', design: 'triage-agent', nodeId: 'agent', title: 'Issue a refund of 40.00 EUR', request: { tool: 'issue-refund', risk: 'StateChanging', arguments: { order: 'A-1012', amount: 40, reason: 'Late delivery' }, schema: { type: 'object', properties: { order: { type: 'string', title: 'Order' }, amount: { type: 'number', title: 'Amount' }, reason: { type: 'string', title: 'Reason' } } }, allowModification: true }, assignees: ['group:finance'], requireApprovers: 1, decidedBy: [], policy: 'State-changing tools wait for approval', raisedAt: at(8), expiresAt: at(-600), onExpiry: 'reject', canDecide: true },
      { id: 'ag:pe_2', workspace: ws, kind: 'toolApproval', runId: 'run_02', app: 'triage-api', design: 'triage-agent', nodeId: 'agent', title: 'Issue a refund of 15.00 EUR', request: { tool: 'issue-refund', risk: 'StateChanging', arguments: { order: 'A-1013', amount: 15, reason: 'Damaged' }, allowModification: true }, assignees: ['group:finance'], requireApprovers: 1, decidedBy: [], policy: 'State-changing tools wait for approval', raisedAt: at(6), expiresAt: at(-600), onExpiry: 'reject', canDecide: true },
      { id: 'wf:in_7', workspace: ws, kind: 'question', runId: 'run_01', app: 'support-chat', design: 'intake', nodeId: 'ask-order', title: 'Which order is this about?', request: { prompt: 'Which order is this about?', schema: { type: 'object', properties: { order: { type: 'string', title: 'Order number' } }, required: ['order'] } }, assignees: ['user:usr_dana'], raisedAt: at(4), canDecide: true },
      { id: 'wf:ap_91', workspace: ws, kind: 'stepApproval', runId: 'run_01', app: 'support-chat', design: 'intake', nodeId: 'refund-ok', title: 'Approve a refund of 240.00 EUR', request: { details: 'Order A-1009, damaged in transit.', allowModification: false }, assignees: ['group:finance'], requireApprovers: 1, decidedBy: [], policy: 'Approval step of the flow', raisedAt: at(19), expiresAt: at(-1_440), onExpiry: 'reject', canDecide: true },
    ],
    // The person's notifications of the inbox (T11.2): two unread whose items wait, and one read whose item was decided.
    notifications: [
      { id: '0190f0aa-0000-7000-8000-00000000b001', workspace: ws, user: dana.id, item: 'wf:in_7', runId: 'run_01', kind: 'question', title: 'Which order is this about?', createdAt: at(4), readAt: null, done: false },
      { id: '0190f0aa-0000-7000-8000-00000000b002', workspace: ws, user: dana.id, item: 'ag:pe_1', runId: 'run_02', kind: 'toolApproval', title: 'Issue a refund of 40.00 EUR', createdAt: at(8), readAt: null, done: false },
      { id: '0190f0aa-0000-7000-8000-00000000b003', workspace: ws, user: dana.id, item: 'wf:ap_80', runId: 'run_01', kind: 'stepApproval', title: 'Approve a refund of 90.00 EUR', createdAt: at(3_000), readAt: at(2_900), done: true },
    ],
    notificationSettings: [{ id: ws, workspace: ws, email: true }],
    // Grants on resources (T4.3): a person on a solution, a group on an app.
    grants: [
      { id: '0190f0aa-0000-7000-8000-00000000c001', workspace: ws, resource: { kind: 'solution', id: 'sol_support' }, subject: { kind: 'user', id: sam.id, name: sam.name }, role: 'editor', grantedBy: `user:${dana.id}`, grantedAt: at(5_000) },
      { id: '0190f0aa-0000-7000-8000-00000000c002', workspace: ws, resource: { kind: 'app', id: 'app_chat' }, subject: { kind: 'group', id: 'grp_finance', name: 'finance' }, role: 'reader', grantedBy: `user:${dana.id}`, grantedAt: at(4_000) },
    ],
    catalogue: [
      { id: 'agent', typeId: 'agent', typeVersion: '1', displayName: 'Agent', description: 'A model with instructions and tools.', category: 'ai', kinds: ['flow', 'team'], role: 'step', provider: 'studio', configSchema: { type: 'object' }, inputs: [{ name: 'in', dataType: 'any' }], outputs: [{ name: 'out', dataType: 'message' }], requestPorts: [], requires: [], repeatable: true, enabled: true },
      { id: 'switch', typeId: 'switch', typeVersion: '1', displayName: 'Switch', description: 'Chooses a branch by rules.', category: 'logic', kinds: ['flow'], role: 'step', provider: 'studio', configSchema: { type: 'object' }, inputs: [{ name: 'in', dataType: 'any' }], outputs: [{ name: 'else', dataType: 'any' }], configuredOutputs: '/cases', requestPorts: [], requires: [], repeatable: true, enabled: true },
      { id: 'approval', typeId: 'approval', typeVersion: '1', displayName: 'Approval', description: 'Waits for a person to approve.', category: 'people', kinds: ['flow'], role: 'step', provider: 'studio', configSchema: { type: 'object' }, inputs: [{ name: 'in', dataType: 'any' }], outputs: [{ name: 'approved', dataType: 'any' }, { name: 'rejected', dataType: 'any' }], requestPorts: ['approval'], requires: [], repeatable: true, enabled: true },
      { id: 'retrieve', typeId: 'retrieve', typeVersion: '1', displayName: 'Retrieve', description: 'Finds passages in a context layer.', category: 'context', kinds: ['flow'], role: 'step', provider: 'studio', configSchema: { type: 'object' }, inputs: [{ name: 'in', dataType: 'text' }], outputs: [{ name: 'out', dataType: 'passages' }], requestPorts: [], requires: ['context'], repeatable: true, enabled: true },
    ],
  };
}
