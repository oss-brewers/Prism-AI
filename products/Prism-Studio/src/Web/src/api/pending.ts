// The routes design 08 lists and Studio does not serve yet (L10, section 3.2). Each is typed here in the generated schema's form, with the
// work package that will serve it, so that every screen is written against its real shape and answered meanwhile by the mock server
// (src/mocks). When a package serves a route, it moves the route out of this file: PendingRoutes.test.ts fails while a route is both here and
// in openapi/v1.json. Shapes follow L09 where it fixes them; the rest are refined by the package that serves the route.
import type { ApiErrorShape } from './problems';

// ---------------------------------------------------------------------------------------------------------------------------------------
// Shapes
// ---------------------------------------------------------------------------------------------------------------------------------------

export interface Page<T> {
  items: T[];
  nextCursor?: string;
}

export interface Person {
  id: string;
  name: string;
}

/** An entity whose shape its serving package fixes. */
export interface Item {
  id: string;
  [field: string]: unknown;
}

export interface Operation {
  id: string;
  state: 'queued' | 'running' | 'succeeded' | 'failed';
  progress?: number;
  result?: unknown;
  error?: { code: string; message: string };
}

export interface Me {
  id: string;
  name: string;
  email: string;
  workspaces: { id: string; slug: string; name: string; role: string }[];
  mfa: { enrolled: boolean; methods: string[] };
  /** The deployment's operator, who sees Admin (design 12, section 3). */
  isOperator?: boolean;
  /** May create workspaces (a deployment setting). */
  canCreateWorkspaces?: boolean;
  locale?: string;
  /** The session's expiry times (L08, section 1.1), for the warning two minutes ahead (design 12, section 9). */
  session?: { idleExpiresAt: string; absoluteExpiresAt: string };
}

/** How this deployment signs people in (design 12, section 6.1; L08, section 1.1). */
export interface AuthOptions {
  /** `single`: one workspace and an implicit owner, so sign-in is skipped. */
  tenancy: 'single' | 'multi';
  password: boolean;
  passkeys: boolean;
  providers: { id: string; name: string }[];
}

/** A password accepted, with the second factor still to give: the session can reach only the second-factor routes. */
export interface SecondFactorNeeded {
  mfaRequired: true;
  methods: ('totp' | 'passkey' | 'recovery')[];
}

export type SignInResult = Me | SecondFactorNeeded;

/** WebAuthn options as JSON: binary fields in base64url (lib/webauthn.ts converts them). */
export type PasskeyOptions = Record<string, unknown> & { challenge: string };

export interface UserSession {
  id: string;
  current: boolean;
  agent: string;
  address: string;
  createdAt: string;
  lastSeenAt: string;
}

export interface Passkey {
  id: string;
  name: string;
  createdAt: string;
  lastUsedAt?: string;
}

export interface Invitation {
  id: string;
  email: string;
  role: string;
  invitedBy: Person;
  invitedAt: string;
  expiresAt: string;
}

/** A group: Studio's own, or one an identity provider sends, mapped to a role (design 12, section 6.12). */
export interface Group {
  id: string;
  name: string;
  source: 'local' | 'provider';
  role?: string;
  members: string[];
}

export interface Workspace {
  id: string;
  slug: string;
  name: string;
  state: 'provisioning' | 'active' | 'suspended' | 'deleting';
  role: string;
  etag?: string;
}

export interface Member {
  id: string;
  person: Person & { email: string };
  role: string;
  groups: string[];
  joinedAt: string;
}

export type DesignKind = 'agent' | 'flow' | 'team' | 'context';

export interface Solution {
  id: string;
  slug: string;
  name: string;
  description?: string;
  designs: number;
  apps: number;
  updatedAt: string;
  updatedBy: Person;
  etag?: string;
}

export interface Design {
  id: string;
  slug: string;
  name: string;
  kind: DesignKind;
  solution: string;
  latestVersion?: number;
  /** For a context layer, the version whose templates are current (`:activate`). */
  activeVersion?: number;
  draftRevision: number;
  updatedAt: string;
  updatedBy: Person;
  etag?: string;
}

/** A template of the gallery (design 12, section 6.2): a solution with one design of its kind, ready to adapt. */
export interface GalleryTemplate {
  id: string;
  name: string;
  kind: DesignKind;
  description: string;
  document: DesignDocument;
}

/** A model a connection offers (design 12, section 6.9). */
export interface ModelEntry {
  id: string;
  name: string;
  connection: string;
  /** The price of a typical call (design 12, section 6.9): for the model picker and the estimates on nodes. */
  typicalCall?: { cost: number; currency: string };
}

/** Use over time (design 12, section 6.11): a day's cost and tokens; a cost the model plane could not price is absent, its calls counted. */
export interface UsagePoint {
  day: string;
  cost?: string | null;
  currency: string;
  inputTokens: number;
  outputTokens: number;
  unpricedCalls: number;
}

/** Use summed by model, app, design or person. */
export interface UsageSum {
  key: string;
  label: string;
  cost?: string | null;
  inputTokens: number;
  outputTokens: number;
  calls: number;
  unpricedCalls: number;
}

export interface AuditEntry {
  id: string;
  at: string;
  actorKind: string;
  actor: string;
  action: string;
  target: string;
  targetId: string;
  outcome: string;
  details?: Record<string, string>;
}

export interface EvaluationSet {
  id: string;
  slug: string;
  name: string;
  design: string;
  cases: number;
  lastRun?: { id: string; version: number; passed: number; total: number; at: string };
}

export interface EvaluationRun {
  id: string;
  version: number;
  state: 'queued' | 'running' | 'succeeded' | 'failed';
  progress: number;
  passed: number;
  failed: number;
  total: number;
  startedAt: string;
  cases?: { id: string; input: string; expected?: string; output?: string; passed: boolean; score?: number; note?: string }[];
}

export interface HealthComponent {
  name: string;
  status: 'healthy' | 'degraded' | 'unhealthy';
  reachable: boolean;
  version?: string;
  supported: boolean;
  /** What a degraded component affects, in words. */
  affects?: string[];
}

/** A workspace as the operator sees it (design 12, section 6.13). */
export interface AdminWorkspace {
  slug: string;
  name: string;
  state: 'provisioning' | 'active' | 'suspended' | 'deleting';
  owners: string[];
  members: number;
  usage?: { cost?: string | null; currency: string };
}

/** A connection to a context component (design 08, section 2.3): its state is checked, and an unreachable one is said in a banner. */
export interface ContextBinding {
  id: string;
  name: string;
  url?: string;
  state: 'reachable' | 'unreachable' | 'unsupported' | 'unknown';
  version?: string;
  message?: string;
}

/** A context layer's draft run over one document (the sample pane): each stage's result in order. */
export interface DraftSample {
  document: string;
  stages: { nodeId: string; stage: string; label: string; summary: string; items: string[] }[];
}

/** How long a workspace keeps what its runs leave behind (design 12, section 6.12), in days; null keeps it until deleted. */
export interface Retention {
  runsDays: number | null;
  sessionsDays: number | null;
  transcriptsDays: number | null;
}

/** The workspace's model settings (design 12, section 6.9): its version guards a concurrent edit. A connection's credential is never read back. */
export interface ModelSettings {
  version: number;
  connections: { name: string; provider: string; endpoint: string; credentialSet: boolean }[];
  defaults: Record<string, string>;
  routes: { name: string; models: string[] }[];
  quotas: { name: string; limit: number; used: number; unit: string }[];
}

/** What a change of the model settings sends: the version it was made against, and a credential only when one is set or replaced. */
export interface ModelSettingsChange {
  version: number;
  connections?: { name: string; provider: string; endpoint: string; credential?: string }[];
  defaults?: Record<string, string>;
  routes?: { name: string; models: string[] }[];
}

export type Risk = 'ReadOnly' | 'StateChanging' | 'Destructive';

/** A tool of the catalogue (STU-CAT-4): its risk and whether a call waits for approval under the workspace's policy. */
export interface ToolEntry {
  id: string;
  slug: string;
  name: string;
  description?: string;
  risk: Risk;
  source: 'openapi' | 'http' | 'mcp' | 'builtin' | string;
  /** Whether a call waits for a person under the policy, and the rule that says so. */
  waitsForApproval: boolean;
  approvalRule?: string;
  inputSchema?: Record<string, unknown>;
  request?: { method: string; url: string; headers?: Record<string, string> };
  credential?: string;
}

export interface McpServer {
  id: string;
  slug: string;
  name: string;
  url: string;
  tools: { name: string; risk: Risk }[];
  /** After a refresh, the tools that differ from the accepted ones, until accepted. */
  pending?: { added: { name: string; risk: Risk }[]; removed: string[]; changed: { name: string; risk: Risk }[] };
}

export interface Skill {
  id: string;
  slug: string;
  name: string;
  latestVersion: number;
  files: string[];
}

export interface SkillVersion {
  number: number;
  createdAt: string;
  createdBy: string;
  files: string[];
  /** The files added, removed and changed against the version before. */
  changes?: { added: string[]; removed: string[]; changed: string[] };
}

/** A design's document, schema 2.0 (design 03, section 1; L03). canvas/document.ts types it fully. */
export interface DesignDocument {
  schemaVersion: string;
  kind: DesignKind;
  settings?: Record<string, unknown>;
  variables?: { conversation?: { key: string; type?: string; default?: unknown }[]; environment?: { key: string; secret?: boolean; credential?: string }[] };
  nodes: { id: string; type: string; name?: string; config?: Record<string, unknown>; body?: { nodes: unknown[]; edges: unknown[] }; [field: string]: unknown }[];
  edges: { from: string; to: string; port?: string; [field: string]: unknown }[];
  layout?: Record<string, { x: number; y: number }>;
  [field: string]: unknown;
}

export interface Finding {
  code: string;
  severity: 'error' | 'warning' | 'info';
  nodeId?: string;
  pointer?: string;
  message: string;
  fix?: string;
  relatedNodeId?: string;
  arguments?: Record<string, string>;
}

/** L09, section 2.1. */
export interface Draft {
  designId: string;
  kind: DesignKind;
  revision: number;
  documentHash: string;
  document: DesignDocument;
  upgradedFrom: string | null;
  lock?: { holder: Person; until: string; mine: boolean };
  findings: { forHash: string; items: Finding[] };
  updatedBy: Person;
  updatedAt: string;
}

export interface DraftSaved {
  revision: number;
  documentHash: string;
  updatedAt: string;
}

/** L09, section 2.2. */
export interface ValidationResult {
  forHash: string;
  passesRun: number[];
  counts: { error: number; warning: number; info: number };
  findings: Finding[];
}

export interface Version {
  id: string;
  number: number;
  documentHash: string;
  publishedAt: string;
  publishedBy: Person;
  notes?: string;
}

/** L09, section 2.3. */
export interface Publication {
  version: Version;
  unchanged: boolean;
  entry: { kind: string; name: string; version: string };
  artefacts: { kind: string; name: string; version: string; hash: string }[];
  pins: Record<string, unknown>;
  warnings: Finding[];
  liveIn: string[];
}

/** L09, section 2.4. */
export interface NodeDescriptor {
  typeId: string;
  typeVersion: string;
  displayName: string;
  description: string;
  category: string;
  kinds: DesignKind[];
  role: string;
  provider: string;
  configSchema: Record<string, unknown>;
  inputs: { name: string; dataType: string }[];
  outputs: { name: string; dataType: string }[];
  configuredOutputs?: string;
  outputValues?: { name: string; type: string }[];
  requestPorts: string[];
  requires: string[];
  repeatable: boolean;
  enabled: boolean;
  disabledReason?: string;
  uiHints?: Record<string, string>;
}

export interface NodeCatalogue {
  etag: string;
  capabilities: Capabilities;
  categories: { id: string; name: string }[];
  nodes: NodeDescriptor[];
}

export interface Capabilities {
  context: boolean;
  sandbox: boolean;
  bindings: string[];
}

export interface App {
  id: string;
  slug: string;
  name: string;
  kind: 'chat' | 'api' | 'search' | 'flow';
  /** The design it runs, with its solution's slug for the design's versions. */
  design: { id: string; slug: string; kind: DesignKind; solution: string };
  liveVersion?: number;
  enabled: boolean;
  updatedAt: string;
  etag?: string;
}

export interface ChatSession {
  id: string;
  title: string;
  startedAt: string;
  lastMessageAt: string;
  state: 'idle' | 'running' | 'waiting';
}

/** A message of a conversation, as GET …/messages gives it (L09, section 3.1). */
export interface ChatMessage {
  id: string;
  role: 'user' | 'assistant';
  text: string;
  at: string;
  runId?: string;
  attachments?: { blob: string; name: string }[];
}

/** An uploaded attachment, for a chat turn's `attachments` (L09, section 3.1). */
export interface Attachment {
  blob: string;
  name: string;
  sizeBytes: number;
  mediaType: string;
}

export interface ChatTurn {
  text: string;
  attachments?: { blob: string; name: string }[];
  fields?: Record<string, unknown>;
}

/** An item of the inbox, as L09 section 3.4 gives it (the served view is narrower until T3.5 widens it). */
export interface InboxEntry {
  id: string;
  kind: 'toolApproval' | 'stepApproval' | 'question' | 'change' | string;
  runId: string;
  requestId?: string;
  app?: string;
  design?: string;
  nodeId?: string;
  title?: string;
  request?: {
    details?: string;
    allowModification?: boolean;
    tool?: string;
    risk?: 'ReadOnly' | 'StateChanging' | 'Destructive' | string;
    arguments?: Record<string, unknown>;
    /** The tool's input schema, for Approve with changes. */
    schema?: Record<string, unknown>;
    /** A question's prompt and the schema of its answer. */
    prompt?: string;
  } | null;
  assignees?: string[];
  requireApprovers?: number;
  decidedBy?: { name: string; decision: string; at: string }[];
  policy?: string;
  raisedAt?: string;
  expiresAt?: string;
  onExpiry?: string;
  canDecide?: boolean;
}

/** A step of a run's trace (L09, section 3.3): a node's activation, a model call, a tool call or a child run, with its own steps. */
export interface TraceStep {
  id: string;
  kind: 'node' | 'model' | 'tool' | 'run' | 'retrieval' | string;
  name: string;
  status: string;
  durationMs?: number;
  usage?: { inputTokens?: number; outputTokens?: number; cost?: string; currency?: string };
  input?: unknown;
  output?: unknown;
  steps?: TraceStep[];
}

export interface RunSummary {
  id: string;
  status: 'queued' | 'running' | 'waiting' | 'suspended' | 'completed' | 'failed' | 'cancelled' | 'expired';
  app?: { id: string; slug: string };
  design?: { id: string; slug: string; kind: DesignKind };
  version?: number;
  mode: 'live' | 'test';
  trigger: string;
  startedAt: string;
  finishedAt?: string;
  startedBy?: { kind: string; id: string; name?: string };
  /** A cost the components did not report is absent, and shown as "—", never as zero. */
  usage?: { cost?: string; currency?: string; inputTokens?: number; outputTokens?: number };
}

/** L09, section 3.3: a run's per-node record for the overlay. */
export interface Trace {
  runId: string;
  nodes: { nodeId: string; activations: { status: string; port?: string; durationMs?: number; retries?: number; usage?: { cost?: string; currency?: string }; input?: unknown; output?: unknown }[] }[];
  /** The tree of steps: model calls, tool calls and child runs (a team's members) with their own steps. */
  steps?: TraceStep[];
}

export interface Problem extends Omit<ApiErrorShape, 'retryAfterSeconds' | 'extensions'> {
  type?: string;
}

// ---------------------------------------------------------------------------------------------------------------------------------------
// The path form of openapi-typescript
// ---------------------------------------------------------------------------------------------------------------------------------------

type Json<T> = { 'application/json': T };
type Headers = { [name: string]: unknown };
type Failure = { default: { headers: Headers; content: { 'application/problem+json': Problem } } };

/** A route without path parameters takes none: its params may be left out. */
type Params<PathParams, Query = never> = { query?: Query; header?: never; cookie?: never }
  & ([PathParams] extends [never] ? { path?: never } : { path: PathParams });

/** An operation without a body. */
type Read<P, R, Status extends number = 200> = {
  parameters: P;
  requestBody?: never;
  responses: { [S in Status]: { headers: Headers; content: Json<R> } } & Failure;
};

/** An operation with a JSON body. */
type Write<P, B, R, Status extends number = 200> = {
  parameters: P;
  requestBody: { content: Json<B> };
  responses: { [S in Status]: { headers: Headers; content: Json<R> } } & Failure;
};

/** An operation that answers nothing. */
type Act<P> = {
  parameters: P;
  requestBody?: never;
  responses: { 204: { headers: Headers; content?: never } } & Failure;
};

/** An operation answered with an event stream (L09, section 4). */
/** A GET that answers an event stream (L09, section 5). */
type Events<P> = {
  parameters: P;
  requestBody?: never;
  responses: { 200: { headers: Headers; content: { 'text/event-stream': string } } } & Failure;
};

type Stream<P, B> = {
  parameters: P;
  requestBody: { content: Json<B> };
  responses: { 200: { headers: Headers; content: { 'text/event-stream': string } } } & Failure;
};

type Ws = { workspace: string };
type PageQuery = { cursor?: string; limit?: number; q?: string };
type Rename = { name?: string; description?: string };

// ---------------------------------------------------------------------------------------------------------------------------------------
// The pending routes
// ---------------------------------------------------------------------------------------------------------------------------------------

export interface pendingPaths {
  // Identity and workspaces (design 08, section 2.1)
  '/api/v1/auth/sign-in': { parameters: Params<never>; post: Write<Params<never>, { email: string; password: string }, Me> };
  '/api/v1/auth/sign-out': { parameters: Params<never>; post: Act<Params<never>> };
  '/api/v1/me/mfa': { parameters: Params<never>; get: Read<Params<never>, Me['mfa']> };
  '/api/v1/auth/options': { parameters: Params<never>; get: Read<Params<never>, AuthOptions> };
  '/api/v1/auth/mfa': {
    parameters: Params<never>;
    post: Write<Params<never>, { method: 'totp' | 'recovery'; code: string } | { method: 'passkey'; assertion: Record<string, unknown> }, Me>;
  };
  '/api/v1/auth/passkey/options': { parameters: Params<never>; post: Write<Params<never>, { email?: string }, PasskeyOptions> };
  '/api/v1/auth/passkey': { parameters: Params<never>; post: Write<Params<never>, { assertion: Record<string, unknown> }, Me> };
  '/api/v1/auth/forgot-password': { parameters: Params<never>; post: Write<Params<never>, { email: string }, { sent: true }, 202> };
  /** A navigation, not a call: the browser goes to the identity provider and comes back signed in. */
  '/api/v1/auth/oidc/{provider}': { parameters: Params<{ provider: string }, { return?: string }>; get: Read<Params<{ provider: string }, { return?: string }>, never, 302> };
  '/api/v1/me': { parameters: Params<never>; get: Read<Params<never>, Me>; patch: Write<Params<never>, { name?: string; locale?: string }, Me> };
  '/api/v1/me/sessions': { parameters: Params<never>; get: Read<Params<never>, Page<UserSession>>; delete: Act<Params<never>> };
  '/api/v1/me/sessions/{session}': { parameters: Params<{ session: string }>; delete: Act<Params<{ session: string }>> };
  '/api/v1/me/passkeys': {
    parameters: Params<never>;
    get: Read<Params<never>, Page<Passkey>>;
    post: Write<Params<never>, { name: string; attestation: Record<string, unknown> }, Passkey, 201>;
  };
  '/api/v1/me/passkeys/options': { parameters: Params<never>; post: Write<Params<never>, Record<string, never>, PasskeyOptions> };
  '/api/v1/me/passkeys/{passkey}': { parameters: Params<{ passkey: string }>; delete: Act<Params<{ passkey: string }>> };
  '/api/v1/me/mfa/totp': {
    parameters: Params<never>;
    post: Write<Params<never>, Record<string, never>, { secret: string; uri: string }>;
    delete: Act<Params<never>>;
  };
  '/api/v1/me/mfa/totp:confirm': { parameters: Params<never>; post: Write<Params<never>, { code: string }, { recoveryCodes: string[] }> };
  '/api/v1/workspaces': {
    parameters: Params<never>;
    get: Read<Params<never, PageQuery>, Page<Workspace>>;
    post: Write<Params<never>, { slug: string; name: string }, Operation, 202>;
  };
  '/api/v1/workspaces/{workspace}': {
    parameters: Params<Ws>;
    get: Read<Params<Ws>, Workspace>;
    patch: Write<Params<Ws>, Rename, Workspace>;
  };
  '/api/v1/workspaces/{workspace}/members': {
    parameters: Params<Ws>;
    get: Read<Params<Ws, PageQuery>, Page<Member>>;
  };
  '/api/v1/workspaces/{workspace}/members/{member}': {
    parameters: Params<Ws & { member: string }>;
    patch: Write<Params<Ws & { member: string }>, { role?: string; groups?: string[] }, Member>;
    delete: Act<Params<Ws & { member: string }>>;
  };
  '/api/v1/workspaces/{workspace}/invitations': {
    parameters: Params<Ws>;
    get: Read<Params<Ws>, Page<Invitation>>;
    post: Write<Params<Ws>, { emails: string[]; role: string }, Page<Invitation>, 201>;
  };
  '/api/v1/workspaces/{workspace}/invitations/{invitation}': {
    parameters: Params<Ws & { invitation: string }>;
    delete: Act<Params<Ws & { invitation: string }>>;
  };
  '/api/v1/workspaces/{workspace}/groups': {
    parameters: Params<Ws>;
    get: Read<Params<Ws>, Page<Group>>;
    post: Write<Params<Ws>, { name: string; source?: 'local' | 'provider'; role?: string; members?: string[] }, Group, 201>;
  };
  '/api/v1/workspaces/{workspace}/groups/{group}': {
    parameters: Params<Ws & { group: string }>;
    patch: Write<Params<Ws & { group: string }>, { role?: string | null; members?: string[] }, Group>;
    delete: Act<Params<Ws & { group: string }>>;
  };
  '/api/v1/workspaces/{workspace}/provisioning:retry': { parameters: Params<Ws>; post: Act<Params<Ws>> };
  '/api/v1/workspaces/{workspace}/grants': {
    parameters: Params<Ws>;
    get: Read<Params<Ws>, Page<Item>>;
    post: Write<Params<Ws>, { subject: string; permission: string; resource?: string }, Item, 201>;
  };
  '/api/v1/workspaces/{workspace}/grants/{grant}': {
    parameters: Params<Ws & { grant: string }>;
    delete: Act<Params<Ws & { grant: string }>>;
  };
  '/api/v1/workspaces/{workspace}/retention': {
    parameters: Params<Ws>;
    get: Read<Params<Ws>, Retention>;
    put: Write<Params<Ws>, Retention, Retention>;
  };
  '/api/v1/workspaces/{workspace}/policy:preview': {
    parameters: Params<Ws>;
    post: Write<Params<Ws>, Record<string, unknown>, { affected: { app: string; version: number; rule: string }[] }>;
  };

  // Design (design 08, section 2.2)
  '/api/v1/workspaces/{workspace}/solutions': {
    parameters: Params<Ws>;
    get: Read<Params<Ws, PageQuery>, Page<Solution>>;
    post: Write<Params<Ws>, { slug?: string; name: string; description?: string }, Solution, 201>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}': {
    parameters: Params<Ws & { solution: string }>;
    get: Read<Params<Ws & { solution: string }>, Solution>;
    patch: Write<Params<Ws & { solution: string }>, Rename, Solution>;
    delete: Act<Params<Ws & { solution: string }>>;
  };
  '/api/v1/workspaces/{workspace}/solutions:from-template': {
    parameters: Params<Ws>;
    post: Write<Params<Ws>, { template: string; name: string }, Solution, 201>;
  };
  '/api/v1/workspaces/{workspace}/gallery': { parameters: Params<Ws, { kind?: DesignKind }>; get: Read<Params<Ws, { kind?: DesignKind }>, Page<GalleryTemplate>> };
  '/api/v1/workspaces/{workspace}/solutions/{solution}:export': {
    parameters: Params<Ws & { solution: string }>;
    post: Write<Params<Ws & { solution: string }>, { designs?: string[] }, Operation, 202>;
  };
  '/api/v1/workspaces/{workspace}/solutions:import': {
    parameters: Params<Ws>;
    post: Write<Params<Ws>, { blob: string }, Operation, 202>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/designs': {
    parameters: Params<Ws & { solution: string }>;
    get: Read<Params<Ws & { solution: string }, PageQuery>, Page<Design>>;
    post: Write<Params<Ws & { solution: string }>, { slug?: string; name: string; kind: DesignKind }, Design, 201>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}': {
    parameters: Params<Ws & { solution: string; design: string }>;
    get: Read<Params<Ws & { solution: string; design: string }>, Design>;
    patch: Write<Params<Ws & { solution: string; design: string }>, Rename, Design>;
    delete: Act<Params<Ws & { solution: string; design: string }>>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft': {
    parameters: Params<Ws & { solution: string; design: string }>;
    get: Read<Params<Ws & { solution: string; design: string }>, Draft>;
    put: Write<Params<Ws & { solution: string; design: string }>, { baseHash: string; document: DesignDocument }, DraftSaved>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:validate': {
    parameters: Params<Ws & { solution: string; design: string }>;
    post: Write<Params<Ws & { solution: string; design: string }>, { baseHash?: string; document?: DesignDocument }, ValidationResult>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:lock': {
    parameters: Params<Ws & { solution: string; design: string }>;
    post: Write<Params<Ws & { solution: string; design: string }>, { takeOver?: boolean }, NonNullable<Draft['lock']>>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:unlock': {
    parameters: Params<Ws & { solution: string; design: string }>;
    post: Act<Params<Ws & { solution: string; design: string }>>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft/history': {
    parameters: Params<Ws & { solution: string; design: string }>;
    get: Read<Params<Ws & { solution: string; design: string }, PageQuery>, Page<DraftSaved & { updatedBy: Person }>>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}:publish': {
    parameters: Params<Ws & { solution: string; design: string }>;
    post: Write<Params<Ws & { solution: string; design: string }>, { draftHash: string; notes?: string }, Publication, 201>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions': {
    parameters: Params<Ws & { solution: string; design: string }>;
    get: Read<Params<Ws & { solution: string; design: string }, PageQuery>, Page<Version>>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number}': {
    parameters: Params<Ws & { solution: string; design: string; number: number }>;
    get: Read<Params<Ws & { solution: string; design: string; number: number }>, Version & { document: DesignDocument }>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number}:restore': {
    parameters: Params<Ws & { solution: string; design: string; number: number }>;
    post: Write<Params<Ws & { solution: string; design: string; number: number }>, { draftHash: string }, DraftSaved>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number}/diff': {
    parameters: Params<Ws & { solution: string; design: string; number: number }, { against: string }>;
    get: Read<Params<Ws & { solution: string; design: string; number: number }, { against: string }>, { nodes: Item[]; edges: Item[] }>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/releases': {
    parameters: Params<Ws & { solution: string }>;
    post: Write<Params<Ws & { solution: string }>, { designs: { design: string; draftHash: string }[]; notes?: string }, { publications: Publication[] }, 201>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}:activate': {
    parameters: Params<Ws & { solution: string; design: string }>;
    post: Write<Params<Ws & { solution: string; design: string }>, { version: number }, Operation, 202>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:run': {
    parameters: Params<Ws & { solution: string; design: string }>;
    post: Stream<Params<Ws & { solution: string; design: string }>, { draftHash: string; input: ChatTurn }>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft/nodes/{node}:run': {
    parameters: Params<Ws & { solution: string; design: string; node: string }>;
    post: Stream<Params<Ws & { solution: string; design: string; node: string }>, { draftHash: string; input: Record<string, unknown> }>;
  };

  // Catalogue (design 08, section 2.3)
  '/api/v1/workspaces/{workspace}/catalog/nodes': {
    parameters: Params<Ws, { kind?: DesignKind }>;
    get: Read<Params<Ws, { kind?: DesignKind }>, NodeCatalogue>;
  };
  '/api/v1/workspaces/{workspace}/catalog/capabilities': { parameters: Params<Ws>; get: Read<Params<Ws>, Capabilities> };
  '/api/v1/workspaces/{workspace}/models/settings': {
    parameters: Params<Ws>;
    get: Read<Params<Ws>, ModelSettings>;
    put: Write<Params<Ws>, ModelSettingsChange, ModelSettings>;
  };
  '/api/v1/workspaces/{workspace}/models/catalogue': { parameters: Params<Ws>; get: Read<Params<Ws>, Page<ModelEntry>> };
  '/api/v1/workspaces/{workspace}/models/routes': { parameters: Params<Ws>; get: Read<Params<Ws>, Page<Item>> };
  '/api/v1/workspaces/{workspace}/models/connections/{name}:check': {
    parameters: Params<Ws & { name: string }>;
    post: Write<Params<Ws & { name: string }>, Record<string, never>, { ok: boolean; latencyMs?: number; message?: string }>;
  };
  '/api/v1/workspaces/{workspace}/playground/completions': {
    parameters: Params<Ws>;
    post: Stream<Params<Ws>, { model: string; messages: { role: string; content: string }[]; settings?: Record<string, unknown> }>;
  };
  '/api/v1/workspaces/{workspace}/tools': {
    parameters: Params<Ws>;
    get: Read<Params<Ws, PageQuery>, Page<ToolEntry>>;
    post: Write<Params<Ws>, { name: string; request?: ToolEntry['request']; operation?: string; source?: string; risk?: Risk; inputSchema?: Record<string, unknown> }, ToolEntry, 201>;
  };
  '/api/v1/workspaces/{workspace}/tools:from-openapi': {
    parameters: Params<Ws>;
    post: Write<Params<Ws>, { url?: string; document?: string }, Page<{ id: string; method: string; path: string; summary?: string; risk: Risk }>>;
  };
  '/api/v1/workspaces/{workspace}/tools/{tool}:test': {
    parameters: Params<Ws & { tool: string }>;
    post: Write<Params<Ws & { tool: string }>, { arguments: Record<string, unknown> }, { status: string; result?: unknown; durationMs: number }>;
  };
  '/api/v1/workspaces/{workspace}/tool-credentials': { parameters: Params<Ws>; get: Read<Params<Ws>, Page<Item>> };
  '/api/v1/workspaces/{workspace}/mcp-servers': {
    parameters: Params<Ws>;
    get: Read<Params<Ws>, Page<McpServer>>;
    post: Write<Params<Ws>, { name: string; url: string }, McpServer, 201>;
  };
  '/api/v1/workspaces/{workspace}/mcp-servers/{server}:refresh': {
    parameters: Params<Ws & { server: string }>;
    post: Write<Params<Ws & { server: string }>, Record<string, never>, McpServer>;
  };
  '/api/v1/workspaces/{workspace}/mcp-servers/{server}:accept-tools': {
    parameters: Params<Ws & { server: string }>;
    post: Write<Params<Ws & { server: string }>, { tools: string[] }, McpServer>;
  };
  '/api/v1/workspaces/{workspace}/skills': { parameters: Params<Ws>; get: Read<Params<Ws, PageQuery>, Page<Skill>> };
  '/api/v1/workspaces/{workspace}/skills:import': {
    parameters: Params<Ws>;
    post: Write<Params<Ws>, Record<string, never>, Skill, 201>;
  };
  '/api/v1/workspaces/{workspace}/skills/{skill}/versions': {
    parameters: Params<Ws & { skill: string }>;
    get: Read<Params<Ws & { skill: string }>, Page<SkillVersion>>;
  };
  '/api/v1/workspaces/{workspace}/context-bindings': {
    parameters: Params<Ws>;
    get: Read<Params<Ws>, Page<ContextBinding>>;
    post: Write<Params<Ws>, Record<string, unknown>, ContextBinding, 201>;
  };
  '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:sample': {
    parameters: Params<Ws & { solution: string; design: string }>;
    post: Write<Params<Ws & { solution: string; design: string }>, Record<string, never>, DraftSample>;
  };
  '/api/v1/workspaces/{workspace}/context-bindings/{binding}:check': {
    parameters: Params<Ws & { binding: string }>;
    post: Write<Params<Ws & { binding: string }>, Record<string, never>, { ok: boolean; version?: string; message?: string }>;
  };

  // Apps and runs (design 08, section 2.4)
  '/api/v1/workspaces/{workspace}/apps': {
    parameters: Params<Ws>;
    get: Read<Params<Ws, PageQuery>, Page<App>>;
    post: Write<Params<Ws>, { slug?: string; name: string; kind: App['kind']; design: string }, App, 201>;
  };
  '/api/v1/workspaces/{workspace}/apps/{app}': {
    parameters: Params<Ws & { app: string }>;
    get: Read<Params<Ws & { app: string }>, App>;
    patch: Write<Params<Ws & { app: string }>, Rename & { enabled?: boolean }, App>;
    delete: Act<Params<Ws & { app: string }>>;
  };
  '/api/v1/workspaces/{workspace}/apps/{app}/live': {
    parameters: Params<Ws & { app: string }>;
    put: Write<Params<Ws & { app: string }>, { version: number; reason?: string }, App>;
  };
  '/api/v1/workspaces/{workspace}/apps/{app}/live/history': {
    parameters: Params<Ws & { app: string }>;
    get: Read<Params<Ws & { app: string }>, Page<{ version: number; at: string; by: Person; reason?: string }>>;
  };
  '/api/v1/workspaces/{workspace}/apps/{app}/sessions': {
    parameters: Params<Ws & { app: string }>;
    get: Read<Params<Ws & { app: string }, PageQuery>, Page<ChatSession>>;
  };
  '/api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}/messages': {
    parameters: Params<Ws & { app: string; session: string }>;
    get: Read<Params<Ws & { app: string; session: string }, PageQuery>, Page<ChatMessage>>;
    post: Stream<Params<Ws & { app: string; session: string }>, ChatTurn>;
  };
  '/api/v1/workspaces/{workspace}/apps/{app}/attachments': {
    parameters: Params<Ws & { app: string }>;
    post: Write<Params<Ws & { app: string }>, Record<string, never>, Attachment, 201>;
  };
  '/api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}:cancel': {
    parameters: Params<Ws & { app: string; session: string }>;
    post: Act<Params<Ws & { app: string; session: string }>>;
  };
  '/api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}/feedback': {
    parameters: Params<Ws & { app: string; session: string }>;
    post: Write<Params<Ws & { app: string; session: string }>, { messageId: string; rating: 'up' | 'down'; comment?: string }, Item, 201>;
  };
  '/api/v1/workspaces/{workspace}/runs': {
    parameters: Params<Ws>;
    get: Read<Params<Ws, PageQuery & { app?: string; status?: string }>, Page<RunSummary>>;
  };
  '/api/v1/workspaces/{workspace}/inbox/events': {
    parameters: Params<Ws>;
    get: Events<Params<Ws>>;
  };
  '/api/v1/workspaces/{workspace}/runs/{run}/trace': {
    parameters: Params<Ws & { run: string }>;
    get: Read<Params<Ws & { run: string }>, Trace>;
  };
  '/api/v1/workspaces/{workspace}/runs/{run}/rerun': {
    parameters: Params<Ws & { run: string }>;
    post: Write<Params<Ws & { run: string }>, { version?: number }, RunSummary, 202>;
  };
  '/api/v1/workspaces/{workspace}/apps/{app}/schedules': {
    parameters: Params<Ws & { app: string }>;
    get: Read<Params<Ws & { app: string }>, Page<Item>>;
    post: Write<Params<Ws & { app: string }>, { cron: string; timeZone: string; input?: ChatTurn }, Item, 201>;
  };
  '/api/v1/workspaces/{workspace}/apps/{app}/webhook': {
    parameters: Params<Ws & { app: string }>;
    get: Read<Params<Ws & { app: string }>, { url: string; enabled: boolean }>;
  };
  '/api/v1/workspaces/{workspace}/channels': { parameters: Params<Ws>; get: Read<Params<Ws>, Page<Item>> };
  '/api/v1/public/apps/{token}': {
    parameters: Params<{ token: string }>;
    get: Read<Params<{ token: string }>, { name: string; greeting?: string; theme?: Record<string, string> }>;
  };
  '/api/v1/public/apps/{token}/attachments': {
    parameters: Params<{ token: string }>;
    post: Write<Params<{ token: string }>, Record<string, never>, Attachment, 201>;
  };
  '/api/v1/public/apps/{token}/messages': {
    parameters: Params<{ token: string }>;
    post: Stream<Params<{ token: string }>, ChatTurn & { session?: string }>;
  };

  // Operate (design 08, section 2.5)
  '/api/v1/workspaces/{workspace}/usage': {
    parameters: Params<Ws, { from?: string; to?: string; by?: string }>;
    get: Read<Params<Ws, { from?: string; to?: string; by?: string }>, Page<UsagePoint>>;
  };
  '/api/v1/workspaces/{workspace}/usage/sums': {
    parameters: Params<Ws, { from?: string; to?: string; by?: string }>;
    get: Read<Params<Ws, { from?: string; to?: string; by?: string }>, { currency: string; rows: UsageSum[]; total: UsageSum }>;
  };
  '/api/v1/workspaces/{workspace}/audit': {
    parameters: Params<Ws, PageQuery & { action?: string; actor?: string }>;
    get: Read<Params<Ws, PageQuery & { action?: string; actor?: string }>, Page<AuditEntry>>;
  };
  '/api/v1/workspaces/{workspace}/operations/{id}': {
    parameters: Params<Ws & { id: string }>;
    get: Read<Params<Ws & { id: string }>, Operation>;
  };
  '/api/v1/workspaces/{workspace}/audit:export': {
    parameters: Params<Ws>;
    post: Write<Params<Ws>, { from: string; to: string }, Operation, 202>;
  };
  '/api/v1/workspaces/{workspace}/audit:verify': {
    parameters: Params<Ws>;
    post: Write<Params<Ws>, { from?: string; to?: string }, { valid: boolean; checked: number; firstBreak?: string }>;
  };
  '/api/v1/workspaces/{workspace}/evaluation-sets': {
    parameters: Params<Ws>;
    get: Read<Params<Ws>, Page<EvaluationSet>>;
    post: Write<Params<Ws>, { name: string; design: string }, EvaluationSet, 201>;
  };
  '/api/v1/workspaces/{workspace}/evaluation-sets/{set}/runs': {
    parameters: Params<Ws & { set: string }>;
    get: Read<Params<Ws & { set: string }>, Page<EvaluationRun>>;
    post: Write<Params<Ws & { set: string }>, { version: number }, EvaluationRun, 202>;
  };
  '/api/v1/workspaces/{workspace}/evaluation-sets/{set}/runs/{run}': {
    parameters: Params<Ws & { set: string; run: string }>;
    get: Read<Params<Ws & { set: string; run: string }>, EvaluationRun>;
  };
  '/api/v1/workspaces/{workspace}/evaluation-sets/{set}/comparison': {
    parameters: Params<Ws & { set: string }, { from: string; to: string }>;
    get: Read<Params<Ws & { set: string }, { from: string; to: string }>, { cases: { id: string; input: string; from: boolean; to: boolean }[] }>;
  };
  '/api/v1/workspaces/{workspace}/system/health': {
    parameters: Params<Ws>;
    get: Read<Params<Ws>, { status: 'healthy' | 'degraded' | 'unhealthy'; components: HealthComponent[] }>;
  };
  '/api/v1/workspaces/{workspace}/system/components': { parameters: Params<Ws>; get: Read<Params<Ws>, Page<Item>> };
  '/api/v1/workspaces/{workspace}/webhook-subscriptions': {
    parameters: Params<Ws>;
    get: Read<Params<Ws>, Page<Item>>;
    post: Write<Params<Ws>, { url: string; events: string[] }, Item, 201>;
  };
  '/api/v1/admin/workspaces': { parameters: Params<never>; get: Read<Params<never, PageQuery>, Page<AdminWorkspace>> };
  '/api/v1/admin/workspaces/{workspace}': { parameters: Params<Ws>; delete: Write<Params<Ws>, Record<string, never>, Operation, 202> };
  '/api/v1/admin/workspaces/{workspace}:suspend': { parameters: Params<Ws>; post: Write<Params<Ws>, { reason?: string }, AdminWorkspace> };
  '/api/v1/admin/workspaces/{workspace}:resume': { parameters: Params<Ws>; post: Write<Params<Ws>, Record<string, never>, AdminWorkspace> };
  '/api/v1/admin/policy': { parameters: Params<never>; get: Read<Params<never>, Record<string, unknown>> };
  '/api/v1/admin/usage': { parameters: Params<never>; get: Read<Params<never, { from?: string; to?: string }>, Page<UsageSum>> };
}

// ---------------------------------------------------------------------------------------------------------------------------------------
// The same routes as data: for the mock server and the tests. The types below make the compiler hold the two lists in step.
// ---------------------------------------------------------------------------------------------------------------------------------------

export type Method = 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE';

export interface PendingRoute {
  method: Method;
  path: keyof pendingPaths & string;
  /** The work package that will serve it. */
  servedBy: string;
}

export const pendingRoutes = [
  { method: 'POST', path: '/api/v1/auth/sign-in', servedBy: 'T4.1' },
  { method: 'POST', path: '/api/v1/auth/sign-out', servedBy: 'T4.1' },
  { method: 'GET', path: '/api/v1/me', servedBy: 'T4.1' },
  { method: 'GET', path: '/api/v1/me/mfa', servedBy: 'T4.1' },
  { method: 'PATCH', path: '/api/v1/me', servedBy: 'T4.1' },
  { method: 'GET', path: '/api/v1/auth/options', servedBy: 'T4.1' },
  { method: 'POST', path: '/api/v1/auth/mfa', servedBy: 'T4.1' },
  { method: 'POST', path: '/api/v1/auth/passkey/options', servedBy: 'T4.1' },
  { method: 'POST', path: '/api/v1/auth/passkey', servedBy: 'T4.1' },
  { method: 'POST', path: '/api/v1/auth/forgot-password', servedBy: 'T4.1' },
  { method: 'GET', path: '/api/v1/auth/oidc/{provider}', servedBy: 'T4.1' },
  { method: 'GET', path: '/api/v1/me/sessions', servedBy: 'T4.1' },
  { method: 'DELETE', path: '/api/v1/me/sessions', servedBy: 'T4.1' },
  { method: 'DELETE', path: '/api/v1/me/sessions/{session}', servedBy: 'T4.1' },
  { method: 'GET', path: '/api/v1/me/passkeys', servedBy: 'T4.1' },
  { method: 'POST', path: '/api/v1/me/passkeys', servedBy: 'T4.1' },
  { method: 'POST', path: '/api/v1/me/passkeys/options', servedBy: 'T4.1' },
  { method: 'DELETE', path: '/api/v1/me/passkeys/{passkey}', servedBy: 'T4.1' },
  { method: 'POST', path: '/api/v1/me/mfa/totp', servedBy: 'T4.1' },
  { method: 'DELETE', path: '/api/v1/me/mfa/totp', servedBy: 'T4.1' },
  { method: 'POST', path: '/api/v1/me/mfa/totp:confirm', servedBy: 'T4.1' },
  { method: 'GET', path: '/api/v1/workspaces', servedBy: 'T4.2' },
  { method: 'POST', path: '/api/v1/workspaces', servedBy: 'T4.2' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}', servedBy: 'T4.2' },
  { method: 'PATCH', path: '/api/v1/workspaces/{workspace}', servedBy: 'T4.2' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/members', servedBy: 'T4.2' },
  { method: 'PATCH', path: '/api/v1/workspaces/{workspace}/members/{member}', servedBy: 'T4.2' },
  { method: 'DELETE', path: '/api/v1/workspaces/{workspace}/members/{member}', servedBy: 'T4.2' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/invitations', servedBy: 'T4.2' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/invitations', servedBy: 'T4.2' },
  { method: 'DELETE', path: '/api/v1/workspaces/{workspace}/invitations/{invitation}', servedBy: 'T4.2' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/groups', servedBy: 'T4.3' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/groups', servedBy: 'T4.3' },
  { method: 'PATCH', path: '/api/v1/workspaces/{workspace}/groups/{group}', servedBy: 'T4.3' },
  { method: 'DELETE', path: '/api/v1/workspaces/{workspace}/groups/{group}', servedBy: 'T4.3' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/provisioning:retry', servedBy: 'T4.2' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/grants', servedBy: 'T4.3' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/grants', servedBy: 'T4.3' },
  { method: 'DELETE', path: '/api/v1/workspaces/{workspace}/grants/{grant}', servedBy: 'T4.3' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/retention', servedBy: 'T11.6' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:sample', servedBy: 'T10.3' },
  { method: 'PUT', path: '/api/v1/workspaces/{workspace}/retention', servedBy: 'T11.6' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/policy:preview', servedBy: 'T9.3' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/solutions', servedBy: 'T5.6' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/solutions', servedBy: 'T5.6' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/solutions/{solution}', servedBy: 'T5.6' },
  { method: 'PATCH', path: '/api/v1/workspaces/{workspace}/solutions/{solution}', servedBy: 'T5.6' },
  { method: 'DELETE', path: '/api/v1/workspaces/{workspace}/solutions/{solution}', servedBy: 'T5.6' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/solutions:from-template', servedBy: 'T12.2' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/gallery', servedBy: 'T12.2' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/solutions/{solution}:export', servedBy: 'T12.1' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/solutions:import', servedBy: 'T12.1' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs', servedBy: 'T5.6' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs', servedBy: 'T5.6' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}', servedBy: 'T5.6' },
  { method: 'PATCH', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}', servedBy: 'T5.6' },
  { method: 'DELETE', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}', servedBy: 'T5.6' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft', servedBy: 'T5.6' },
  { method: 'PUT', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft', servedBy: 'T5.6' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:validate', servedBy: 'T5.6' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:lock', servedBy: 'T5.6' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:unlock', servedBy: 'T5.6' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft/history', servedBy: 'T5.6' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}:publish', servedBy: 'T6.5' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions', servedBy: 'T6.5' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number}', servedBy: 'T6.5' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number}:restore', servedBy: 'T6.5' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number}/diff', servedBy: 'T6.5' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/releases', servedBy: 'T6.6' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}:activate', servedBy: 'T10.4' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:run', servedBy: 'T6.6' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft/nodes/{node}:run', servedBy: 'T6.6' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/catalog/nodes', servedBy: 'T5.3' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/catalog/capabilities', servedBy: 'T5.3' },
  { method: 'PUT', path: '/api/v1/workspaces/{workspace}/models/settings', servedBy: 'T8.1' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/models/settings', servedBy: 'T8.1' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/models/catalogue', servedBy: 'T8.1' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/models/routes', servedBy: 'T8.1' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/models/connections/{name}:check', servedBy: 'T8.1' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/playground/completions', servedBy: 'T8.1' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/tools', servedBy: 'T8.2' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/tools', servedBy: 'T8.2' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/tools:from-openapi', servedBy: 'T8.2' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/tools/{tool}:test', servedBy: 'T8.2' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/tool-credentials', servedBy: 'T8.2' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/mcp-servers', servedBy: 'T8.3' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/mcp-servers', servedBy: 'T8.3' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/mcp-servers/{server}:refresh', servedBy: 'T8.3' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/mcp-servers/{server}:accept-tools', servedBy: 'T8.3' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/skills', servedBy: 'T8.4' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/skills:import', servedBy: 'T8.4' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/skills/{skill}/versions', servedBy: 'T8.4' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/context-bindings', servedBy: 'T10.1' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/context-bindings', servedBy: 'T10.1' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/context-bindings/{binding}:check', servedBy: 'T10.1' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/apps', servedBy: 'T9.3' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/apps', servedBy: 'T9.3' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/apps/{app}', servedBy: 'T9.3' },
  { method: 'PATCH', path: '/api/v1/workspaces/{workspace}/apps/{app}', servedBy: 'T9.3' },
  { method: 'DELETE', path: '/api/v1/workspaces/{workspace}/apps/{app}', servedBy: 'T9.3' },
  { method: 'PUT', path: '/api/v1/workspaces/{workspace}/apps/{app}/live', servedBy: 'T9.3' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/apps/{app}/live/history', servedBy: 'T9.3' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/apps/{app}/sessions', servedBy: 'T9.1' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}/messages', servedBy: 'T9.1' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}/messages', servedBy: 'T9.1' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}:cancel', servedBy: 'T9.1' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}/feedback', servedBy: 'T9.1' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/runs', servedBy: 'T11.1' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/runs/{run}/trace', servedBy: 'T11.1' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/inbox/events', servedBy: 'T11.2' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/runs/{run}/rerun', servedBy: 'T11.1' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/apps/{app}/schedules', servedBy: 'T9.4' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/apps/{app}/schedules', servedBy: 'T9.4' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/apps/{app}/webhook', servedBy: 'T9.4' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/channels', servedBy: 'T9.6' },
  { method: 'GET', path: '/api/v1/public/apps/{token}', servedBy: 'T9.2' },
  { method: 'POST', path: '/api/v1/public/apps/{token}/messages', servedBy: 'T9.2' },
  { method: 'POST', path: '/api/v1/public/apps/{token}/attachments', servedBy: 'T9.2' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/apps/{app}/attachments', servedBy: 'T9.1' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/usage', servedBy: 'T11.3' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/usage/sums', servedBy: 'T11.3' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/audit', servedBy: 'T11.4' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/audit:export', servedBy: 'T11.4' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/audit:verify', servedBy: 'T11.4' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/evaluation-sets', servedBy: 'T11.5' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/evaluation-sets', servedBy: 'T11.5' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/evaluation-sets/{set}/runs', servedBy: 'T11.5' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/evaluation-sets/{set}/runs', servedBy: 'T11.5' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/system/health', servedBy: 'T11.4' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/system/components', servedBy: 'T11.4' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/webhook-subscriptions', servedBy: 'T9.4' },
  { method: 'POST', path: '/api/v1/workspaces/{workspace}/webhook-subscriptions', servedBy: 'T9.4' },
  { method: 'GET', path: '/api/v1/admin/workspaces', servedBy: 'T11.4' },
  { method: 'GET', path: '/api/v1/admin/usage', servedBy: 'T11.4' },
  { method: 'DELETE', path: '/api/v1/admin/workspaces/{workspace}', servedBy: 'T11.4' },
  { method: 'POST', path: '/api/v1/admin/workspaces/{workspace}:suspend', servedBy: 'T11.4' },
  { method: 'POST', path: '/api/v1/admin/workspaces/{workspace}:resume', servedBy: 'T11.4' },
  { method: 'GET', path: '/api/v1/admin/policy', servedBy: 'T11.4' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/operations/{id}', servedBy: 'T11.4' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/evaluation-sets/{set}/runs/{run}', servedBy: 'T11.5' },
  { method: 'GET', path: '/api/v1/workspaces/{workspace}/evaluation-sets/{set}/comparison', servedBy: 'T11.5' },
] as const satisfies readonly PendingRoute[];

// The compiler holds the list and the interface in step: every (method, path) of one is in the other.
type Declared = {
  [P in keyof pendingPaths & string]: `${Uppercase<Exclude<keyof pendingPaths[P], 'parameters'> & string>} ${P}`;
}[keyof pendingPaths & string];
type Routes = typeof pendingRoutes;
type Pair<R> = R extends { method: infer M extends string; path: infer P extends string } ? `${M} ${P}` : never;
type Listed = Pair<Routes[number]>;
type Same<A, B> = [A] extends [B] ? ([B] extends [A] ? true : false) : false;
export const listAndTypesAgree: Same<Declared, Listed> = true;
/** For a reader of a compiler error above: what one list has and the other lacks. */
export type OnlyDeclared = Exclude<Declared, Listed>;
export type OnlyListed = Exclude<Listed, Declared>;
