import type { components } from './schema.gen';

// Request bodies and the small responses come from the committed OpenAPI document (schema.gen.ts). The document describes most 200 responses
// only as JSON, so the shapes the console reads are written here from the records the server serialises (Prism.Agents.Abstractions), in the
// server's JSON: camel case, enumerations by their camel-case name, nulls left out.

type Schemas = components['schemas'];

export type DecisionBody = Schemas['DecisionBody'];
export type AnswerBody = Schemas['AnswerBody'];
export type ReasonBody = Schemas['ReasonBody'];
export type TenantBody = Schemas['TenantBody'];
export type SettingsBody = Schemas['SettingsBody'];
export type QuotasBody = Schemas['QuotasBody'];
export type OperationStarted = Schemas['OperationStarted'];
export type ProposedArguments = Schemas['ProposedArguments'];
export type StartedRun = Schemas['StartedRun'];

/** A JSON value, as the server writes `JsonElement`. */
export type Json = null | boolean | number | string | Json[] | { [key: string]: Json };

/** A quota limit. The document types the kind as its ordinal; the server writes and reads its name, and reads the ordinal too. */
export interface QuotaLimit {
  kind: QuotaKindName | number;
  limit: number | string;
}
export const quotaKinds = ['concurrentRuns'] as const;
export type QuotaKindName = (typeof quotaKinds)[number];

/** A page of a list, with the cursor of the next (null or absent on the last). */
export interface Page<T> {
  items: T[];
  nextCursor?: string | null;
}

export const runStatuses = ['pending', 'running', 'waitingForApproval', 'waitingForInput', 'suspended', 'completed', 'failed', 'cancelled'] as const;
export type RunStatus = (typeof runStatuses)[number];
export const terminalStatuses: readonly RunStatus[] = ['completed', 'failed', 'cancelled'];

export interface AgentError {
  code: string;
  kind?: string;
  message: string;
  retryable?: boolean;
}

/** A run record (RunRecord). */
export interface RunRecord {
  tenant: string;
  id: string;
  rootRun: string;
  parentRun?: string;
  depth?: number;
  session: string;
  user?: string;
  agentName: string;
  agentVersion: string;
  activeAgent?: string;
  status: RunStatus;
  statusAt: string;
  hostReference?: string;
  stepCount?: number;
  inputTokens?: number;
  outputTokens?: number;
  cachedTokens?: number;
  cost?: number;
  currency?: string;
  activeTime?: string;
  output?: string;
  endReason?: string;
  error?: AgentError;
  dryRun?: boolean;
  createdAt: string;
  startedAt?: string;
  finishedAt?: string;
}

export const approvalExpiryActions = ['reject', 'endRun', 'approve'] as const;

/** Who may decide an approval, and how (ApproverRules). */
export interface ApproverRules {
  assignees: string[];
  requiredApprovers?: number;
  expiresAfter?: string;
  onExpiry?: string;
  escalationAssignees?: string[];
  allowEdit?: boolean;
  separateFromRequester?: boolean;
}

/** The terms screening wrote with a call that waits for approval (ApprovalTerms). No content. */
export interface ApprovalTerms {
  subject: string;
  rule: string;
  approvers: ApproverRules;
  expiresAt: string;
  reason?: string;
}

/** What a parked run waits for (PendingRequest), from GET /runs/{runId}/pending. */
export interface PendingRequest {
  requestId: string;
  kind: 'approval' | 'input';
  step?: number;
  /** The child run whose step waits, when it is not the run itself. */
  run?: string;
  callId?: string;
  tool?: string;
  approval?: ApprovalTerms;
  /** The question: the agent's words, model output. */
  question?: string;
  answerSchema?: Json;
  expiresAt?: string;
}

/** A pending approval as the queue lists it (ApprovalQueueItem), from GET /approvals. No argument. */
export interface ApprovalQueueItem {
  requestId: string;
  tenant: string;
  run: string;
  agent: string;
  agentVersion?: string;
  step?: number;
  callId?: string;
  tool?: string;
  subject: string;
  rule?: string;
  reason?: string;
  requestedFor?: string;
  assignees?: string[];
  requiredApprovers?: number;
  approvals?: number;
  escalated?: boolean;
  separateFromRequester?: boolean;
  allowEdit?: boolean;
  raisedAt?: string;
  expiresAt: string;
  argumentsSha256?: string;
}

/** What an approver is shown (ApprovalRequestSpec), from GET /runs/{runId}/approvals/{requestId}. */
export interface ApprovalRequestSpec {
  requestId: string;
  subject: string;
  tenant: string;
  agent: string;
  agentVersion: string;
  run: string;
  step: number;
  callId: string;
  tool: string;
  /** JSON null when the caller may not read the run's content (argumentsWithheld). */
  arguments: Json;
  argumentsWithheld?: boolean;
  argumentsSha256: string;
  risk: string;
  requestedFor?: string;
  expiresAt: string;
  onExpiry?: string;
  approvers: ApproverRules;
  rule: string;
  reason?: string;
}

export interface UsageTotals {
  modelCalls?: number;
  inputTokens?: number;
  outputTokens?: number;
  cachedTokens?: number;
  reasoningTokens?: number;
  totalTokens?: number;
}

export interface ChatMessageView {
  role?: string;
  text?: string;
  contents?: { $type?: string; text?: string }[];
}

/** The result of a run that has ended (RunResult). Output and messages only with runs.read_content. */
export interface RunResult {
  run: string;
  status: RunStatus;
  endReason: string;
  output?: string;
  structuredOutput?: Json;
  usage?: UsageTotals;
  estimatedCost?: number;
  currency?: string;
  steps?: number;
  activeTime?: string;
  messages?: ChatMessageView[];
  error?: AgentError;
  dryRun?: boolean;
}

export const fileOrigins = ['input', 'tool', 'sandbox'] as const;

/** A stored file of a run (FileRecord), from GET /runs/{runId}/files. */
export interface FileRecord {
  tenant: string;
  id: string;
  name: string;
  mediaType: string;
  run?: string;
  session?: string;
  origin?: string;
  sizeBytes: number;
  sha256: string;
  createdAt: string;
  expiresAt?: string;
}

export const tenantStatuses = ['active', 'suspended', 'deleting', 'deleted'] as const;
export type TenantStatus = (typeof tenantStatuses)[number];

/** A tenant of the deployment (TenantRecord). */
export interface TenantRecord {
  id: string;
  status: TenantStatus;
  displayName?: string;
  settingsVersion?: number;
  createdAt: string;
  suspendedAt?: string;
}

/** A long-running operation of a tenant (OperationRecord). */
export interface OperationRecord {
  tenant: string;
  id: string;
  kind: string;
  state: 'pending' | 'running' | 'completed' | 'failed' | 'withdrawn' | string;
  target?: string;
  progress?: Record<string, string>;
  requestedBy: string;
  requestedAt: string;
  notBefore?: string;
  deadline?: string;
  completedAt?: string;
  error?: string;
}

/** A rule of a tenant's approval policy (TenantApprovalRule). */
export interface TenantApprovalRule {
  subject: string;
  mode?: 'requireApproval' | 'autonomous' | string;
  assignees?: string[];
  requiredApprovers?: number;
  expiresAfter?: string;
}

export interface TenantApprovalPolicy {
  rules: TenantApprovalRule[];
}

/** The tenant's settings, as JSON: the console shows and edits them as a document, and the server validates them. */
export type TenantSettings = { [key: string]: Json } & { approvals?: TenantApprovalPolicy };

/** A version of the caller's tenant's settings (TenantSettingsVersion); version 0 when it has none of its own. */
export interface TenantSettingsVersion {
  tenant: string;
  version: number;
  settings: TenantSettings;
  changedBy?: string;
  changedAt?: string;
}

/** An event of a run as the stream sends it: the common fields and those of its type. */
export interface RunEvent {
  type?: string;
  run: string;
  rootRun?: string;
  agent?: string;
  step?: number;
  sequence?: number;
  at: string;
  [field: string]: unknown;
}
