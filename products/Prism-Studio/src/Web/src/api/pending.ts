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
  /** Who may register an account themselves (Prism:Studio:Identity:Registration). Studio does not send it yet: absent, sign-in offers no
   *  sign-up, and the sign-up page and an invitation still work, the host refusing what its setting does not allow. */
  registration?: 'closed' | 'open' | 'invitation';
  /** Whether the first administrator can still be set up (no account exists yet). Studio does not send it yet: absent, sign-in links to
   *  the set-up page, which says so when it is too late. */
  bootstrap?: boolean;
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
  lastUsedAt?: string | null;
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
  /** Absent or null when the group holds no role in the workspace. */
  role?: string | null;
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

/** A template of the gallery (design 12, section 6.2; served by T12.2): a solution package, shown by its entry design's kind and document, ready to
 *  adapt. `asks` is what the short form of creating a solution from it maps: its model targets and its context bindings. */
export interface GalleryTemplate {
  id: string;
  name: string;
  kind: DesignKind;
  description: string;
  document: DesignDocument;
  category?: string;
  /** studio, extension, file (an operator's) or workspace. */
  source?: string;
  requires?: string[];
  designs?: { slug: string; kind: DesignKind; name: string }[];
  asks?: { models: string[]; bindings: string[] };
}

/** A model a connection offers (design 12, section 6.9). */
export interface ModelEntry {
  id: string;
  name: string;
  connection: string;
  /** Chat, Embedding or Rerank. */
  kind?: string;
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

/** Use summed by model, app, design or person. A cost is null when any call had no price; the part that had one is pricedCost (T11.3). */
export interface UsageSum {
  key: string;
  label: string;
  cost?: string | null;
  pricedCost?: string | null;
  inputTokens: number;
  outputTokens: number;
  calls: number;
  unpricedCalls: number;
}

/** A workspace as the operator sees it (design 12, section 6.13). */
export interface AdminWorkspace {
  slug: string;
  name: string;
  state: 'provisioning' | 'active' | 'suspended' | 'deleting';
  owners: string[];
  members: number;
  usage?: { cost?: string | null; currency: string; unpricedCalls?: number };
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
  connections: { name: string; provider: string; endpoint: string; credentialSet: boolean; allowInsecureTransport?: boolean }[];
  defaults: Record<string, string>;
  routes: { name: string; models: string[] }[];
  quotas: { name: string; limit: number; used: number; unit: string }[];
}

/** What a change of the model settings sends: the version it was made against, and a credential only when one is set or replaced. */
export interface ModelSettingsChange {
  version: number;
  connections?: { name: string; provider: string; endpoint: string; credential?: string; allowInsecureTransport?: boolean }[];
  defaults?: Record<string, string>;
  routes?: { name: string; models: string[] }[];
}

export type Risk = 'ReadOnly' | 'StateChanging' | 'Destructive';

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

/** A release of a solution as its list shows it (L09, section 2.3): each design it published with the version it gave. */
export interface Release {
  id: string;
  number: number;
  publishedAt: string;
  publishedBy: Person;
  notes?: string;
  publications: { design: string; version: number }[];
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
  /** The apps the publication set live on the version (`setLive`), by slug: every one it named, or none was published. */
  live?: { app: string; version: number; from?: number }[];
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
  /** The server's kinds (AppKind): a flow is served by a chat, API, schedule, webhook or channel app, never by a kind of its own. */
  kind: 'chat' | 'api' | 'schedule' | 'webhook' | 'channel' | 'search';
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

/** A message of a conversation, as GET …/messages gives it (L09, section 3.1; served since T9.1): a notice is what the run asked, or why it
 * ended without an answer. */
export interface ChatMessage {
  id: string;
  role: 'user' | 'assistant' | 'notice' | 'system';
  text: string;
  at: string;
  runId?: string | null;
  attachments?: { blob: string; name: string; mediaType?: string; sizeBytes?: number | string }[] | null;
  citations?: unknown;
  feedback?: { rating: string; comment?: string | null } | null;
  suggestions?: string[] | null;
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

// Since T12.2 no route is pending: the helpers are exported, so that they are kept for the next route a package adds before it serves it.
type Json<T> = { 'application/json': T };
type Headers = { [name: string]: unknown };
type Failure = { default: { headers: Headers; content: { 'application/problem+json': Problem } } };

/** A route without path parameters takes none: its params may be left out. */
export type Params<PathParams, Query = never> = { query?: Query; header?: never; cookie?: never }
  & ([PathParams] extends [never] ? { path?: never } : { path: PathParams });

/** An operation without a body. */
export type Read<P, R, Status extends number = 200> = {
  parameters: P;
  requestBody?: never;
  responses: { [S in Status]: { headers: Headers; content: Json<R> } } & Failure;
};

/** An operation with a JSON body. */
export type Write<P, B, R, Status extends number = 200> = {
  parameters: P;
  requestBody: { content: Json<B> };
  responses: { [S in Status]: { headers: Headers; content: Json<R> } } & Failure;
};

export type Ws = { workspace: string };

// ---------------------------------------------------------------------------------------------------------------------------------------
// The pending routes
// ---------------------------------------------------------------------------------------------------------------------------------------

// eslint-disable-next-line @typescript-eslint/no-empty-object-type -- no route is pending since T12.2; a package that adds one adds it here
export interface pendingPaths {
  // Identity and workspaces (design 08, section 2.1)

  // Design (design 08, section 2.2): the gallery is served from T12.2

  // Catalogue (design 08, section 2.3): a context layer's sample is served from T10.3

  // Apps and runs (design 08, section 2.4)

  // Operate (design 08, section 2.5): usage is served from T11.3, evaluation from T11.5
}

// ---------------------------------------------------------------------------------------------------------------------------------------
// The same routes as data: for the mock server and the tests. The types below make the compiler hold the two lists in step.
// ---------------------------------------------------------------------------------------------------------------------------------------

export type Method = 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE';

/** A pending route's path: one of pendingPaths, or any path while none is pending (since T12.2), so that the mock's code over routes still reads. */
type PendingPath = [keyof pendingPaths & string] extends [never] ? string : keyof pendingPaths & string;

export interface PendingRoute {
  method: Method;
  path: PendingPath;
  /** The work package that will serve it. */
  servedBy: string;
}

const listed = [] as const satisfies readonly PendingRoute[];

export const pendingRoutes: readonly PendingRoute[] = listed;

// The compiler holds the list and the interface in step: every (method, path) of one is in the other.
type Declared = {
  [P in keyof pendingPaths & string]: `${Uppercase<Exclude<keyof pendingPaths[P], 'parameters'> & string>} ${P}`;
}[keyof pendingPaths & string];
type Routes = typeof listed;
type Pair<R> = R extends { method: infer M extends string; path: infer P extends string } ? `${M} ${P}` : never;
type Listed = Pair<Routes[number]>;
type Same<A, B> = [A] extends [B] ? ([B] extends [A] ? true : false) : false;
export const listAndTypesAgree: Same<Declared, Listed> = true;
/** For a reader of a compiler error above: what one list has and the other lacks. */
export type OnlyDeclared = Exclude<Declared, Listed>;
export type OnlyListed = Exclude<Listed, Declared>;
