// Studio's problem codes in words (design 12, section 8; L09, section 6). Each code names the sentence a person reads and the next step the
// screen offers; ErrorState, the toasts and the forms all read this one map. A code the client does not know (a component's code passed
// through, a new one) falls back to the problem's own detail and the trace identifier (STU-UX-5).
import { ApiError, internalCode, isAbort, unreachableCode, type ApiErrorShape } from '@/api/problems';
import type { TextKey } from '@/i18n/i18n';

/** What the screen offers after the sentence. */
export type NextStep =
  | 'retry' // a Retry button
  | 'wait' // a countdown from Retry-After, then Retry
  | 'signIn' // sign in again, returning here
  | 'askAdmin' // who can do it
  | 'fixFields' // the form places the errors on its fields
  | 'reload' // the object changed: load it again
  | 'review' // someone else changed it: review, then save again
  | 'openPolicy' // the workspace's policy decides; an administrator can change it
  | 'showDecision' // someone already decided
  | 'contactBuilder' // the app's builder
  | 'none';

export interface ProblemMessage {
  text: TextKey;
  step: NextStep;
}

export const problemMessages: Readonly<Record<string, ProblemMessage>> = {
  'studio.auth.required': { text: 'problem.authRequired', step: 'signIn' },
  'studio.auth.mfa_required': { text: 'problem.mfaRequired', step: 'signIn' },
  'studio.auth.sign_in_failed': { text: 'problem.signInFailed', step: 'none' },
  'studio.auth.forbidden': { text: 'problem.forbidden', step: 'askAdmin' },
  'studio.auth.component_refused': { text: 'problem.componentRefused', step: 'askAdmin' },
  'studio.auth.forgery_failed': { text: 'problem.forgeryFailed', step: 'reload' },
  'studio.auth.https_required': { text: 'problem.httpsRequired', step: 'none' },
  'studio.auth.registration_closed': { text: 'problem.registrationClosed', step: 'askAdmin' },
  'studio.auth.email_unconfirmed': { text: 'problem.emailUnconfirmed', step: 'none' },
  'studio.auth.token_invalid': { text: 'problem.tokenInvalid', step: 'none' },
  'studio.auth.second_factor_expired': { text: 'problem.secondFactorExpired', step: 'signIn' },
  'studio.auth.external_provider_unknown': { text: 'problem.externalProviderUnknown', step: 'none' },
  'studio.auth.external_state_invalid': { text: 'problem.externalStateInvalid', step: 'signIn' },
  'studio.auth.external_email_unverified': { text: 'problem.externalEmailUnverified', step: 'none' },
  'studio.auth.external_failed': { text: 'problem.externalFailed', step: 'signIn' },
  'studio.auth.bootstrap_unavailable': { text: 'problem.bootstrapUnavailable', step: 'none' },
  'studio.auth.bootstrap_code_invalid': { text: 'problem.bootstrapCodeInvalid', step: 'fixFields' },
  'studio.mfa.code_invalid': { text: 'problem.mfaCodeInvalid', step: 'fixFields' },
  'studio.mfa.not_started': { text: 'problem.mfaNotStarted', step: 'retry' },
  'studio.mfa.not_enrolled': { text: 'problem.mfaNotEnrolled', step: 'none' },
  'studio.mfa.passkey_invalid': { text: 'problem.passkeyInvalid', step: 'retry' },
  'studio.mfa.passkey_not_found': { text: 'problem.passkeyNotFound', step: 'reload' },
  'studio.user.email_taken': { text: 'problem.emailTaken', step: 'fixFields' },
  'studio.user.password_mismatch': { text: 'problem.passwordMismatch', step: 'fixFields' },
  'studio.user.last_platform_admin': { text: 'problem.lastOperator', step: 'none' },
  'studio.user.not_found': { text: 'problem.userNotFound', step: 'none' },
  'studio.user.own_account': { text: 'problem.ownAccount', step: 'none' },
  'studio.workspace.not_active': { text: 'problem.workspaceNotActive', step: 'none' },
  'studio.workspace.second_factor_required': { text: 'problem.secondFactorRequired', step: 'none' },
  'studio.workspace.last_owner': { text: 'problem.workspaceLastOwner', step: 'none' },
  'studio.invitation.invalid': { text: 'problem.invitationInvalid', step: 'none' },
  'studio.not_found': { text: 'problem.notFound', step: 'none' },
  'studio.validation': { text: 'problem.validation', step: 'fixFields' },
  'studio.idempotency.mismatch': { text: 'problem.idempotencyMismatch', step: 'reload' },
  'studio.design.draft_changed': { text: 'problem.draftChanged', step: 'review' },
  'studio.design.locked': { text: 'problem.designLocked', step: 'none' },
  'studio.design.invalid': { text: 'problem.designInvalid', step: 'fixFields' },
  'studio.design.too_large': { text: 'problem.designTooLarge', step: 'none' },
  'studio.design.unreadable': { text: 'problem.designUnreadable', step: 'none' },
  'studio.node.not_runnable': { text: 'problem.nodeNotRunnable', step: 'none' },
  'studio.publish.unresolved': { text: 'problem.publishUnresolved', step: 'fixFields' },
  'studio.publish.conflict': { text: 'problem.publishConflict', step: 'reload' },
  'studio.publish.artefact_collision': { text: 'problem.publishCollision', step: 'retry' },
  'studio.context.not_installed': { text: 'problem.contextNotInstalled', step: 'none' },
  'studio.context.unavailable': { text: 'problem.contextUnavailable', step: 'retry' },
  'studio.context.rejected': { text: 'problem.contextRejected', step: 'fixFields' },
  'studio.catalogue.in_use': { text: 'problem.catalogueInUse', step: 'none' },
  'studio.catalogue.outside_policy': { text: 'problem.outsidePolicy', step: 'openPolicy' },
  'studio.mcp.tools_changed': { text: 'problem.mcpToolsChanged', step: 'review' },
  'studio.policy.exceeds_deployment': { text: 'problem.exceedsDeployment', step: 'fixFields' },
  'studio.policy.version_changed': { text: 'problem.policyVersionChanged', step: 'review' },
  'studio.model.bad_target': { text: 'problem.modelBadTarget', step: 'fixFields' },
  'studio.app.not_live': { text: 'problem.appUnavailable', step: 'contactBuilder' },
  'studio.app.disabled': { text: 'problem.appUnavailable', step: 'contactBuilder' },
  'studio.app.invalid': { text: 'problem.appInvalid', step: 'fixFields' },
  'studio.app.gate_failed': { text: 'problem.appGateFailed', step: 'none' },
  'studio.app.version_unknown': { text: 'problem.appVersionUnknown', step: 'reload' },
  'studio.session.busy': { text: 'problem.sessionBusy', step: 'retry' },
  'studio.session.waiting': { text: 'problem.sessionWaiting', step: 'none' },
  'studio.inbox.already_decided': { text: 'problem.alreadyDecided', step: 'showDecision' },
  'studio.inbox.not_assigned': { text: 'problem.notAssigned', step: 'none' },
  'studio.rate_limited': { text: 'problem.rateLimited', step: 'wait' },
  'studio.plane.unavailable': { text: 'problem.planeUnavailable', step: 'retry' },
  'studio.plane.unsupported': { text: 'problem.planeUnsupported', step: 'none' },
  'studio.plane.version_conflict': { text: 'problem.planeVersionConflict', step: 'reload' },
  'studio.plane.invalid_request': { text: 'problem.planeInvalidRequest', step: 'retry' },
  'studio.webhook.signature': { text: 'problem.webhookSignature', step: 'none' },
  'studio.webhook.replay': { text: 'problem.webhookReplay', step: 'none' },
  'studio.import.unmapped': { text: 'problem.importUnmapped', step: 'none' },
  'studio.account.deletion_unconfirmed': { text: 'problem.deletionUnconfirmed', step: 'fixFields' },
  'studio.account.owns_workspaces': { text: 'problem.ownsWorkspaces', step: 'none' },
  'studio.attachment.refused': { text: 'problem.attachmentRefused', step: 'contactBuilder' },
  'studio.attachment.too_large': { text: 'problem.attachmentTooLarge', step: 'contactBuilder' },
  'studio.channel.platform_unknown': { text: 'problem.channelPlatformUnknown', step: 'askAdmin' },
  'studio.channel.refused': { text: 'problem.channelRefused', step: 'fixFields' },
  'studio.group.not_found': { text: 'problem.groupNotFound', step: 'reload' },
  'studio.scim_token.invalid': { text: 'problem.scimTokenInvalid', step: 'none' },
  'studio.scim_token.not_found': { text: 'problem.scimTokenNotFound', step: 'reload' },
  'studio.app.changed': { text: 'problem.appChanged', step: 'reload' },
  'studio.channel.name_taken': { text: 'problem.channelNameTaken', step: 'fixFields' },
  'studio.context.refused': { text: 'problem.contextRefused', step: 'retry' },
  'studio.evaluation.case_exists': { text: 'problem.evaluationCaseExists', step: 'fixFields' },
  'studio.evaluation.invalid': { text: 'problem.evaluationInvalid', step: 'fixFields' },
  'studio.evaluation.set_exists': { text: 'problem.evaluationSetExists', step: 'fixFields' },
  'studio.evaluation.set_in_use': { text: 'problem.evaluationSetInUse', step: 'none' },
  'studio.privacy.incomplete': { text: 'problem.privacyIncomplete', step: 'retry' },
  'studio.run.input_unavailable': { text: 'problem.runInputUnavailable', step: 'none' },
  'studio.runtime.guardrail_settings': { text: 'problem.runtimeGuardrailSettings', step: 'none' },
  'studio.runtime.mcp_not_registered': { text: 'problem.runtimeMcpNotRegistered', step: 'none' },
  'studio.runtime.mcp_unavailable': { text: 'problem.runtimeMcpUnavailable', step: 'askAdmin' },
  'studio.runtime.skills_unavailable': { text: 'problem.runtimeSkillsUnavailable', step: 'askAdmin' },
  'studio.runtime.tool_settings': { text: 'problem.runtimeToolSettings', step: 'none' },
  'studio.runtime.unknown_guardrail': { text: 'problem.runtimeUnknownGuardrail', step: 'askAdmin' },
  'studio.runtime.unknown_tool_source': { text: 'problem.runtimeUnknownToolSource', step: 'askAdmin' },
  'studio.runtime.unsupported_part': { text: 'problem.runtimeUnsupportedPart', step: 'none' },
  'studio.webhook.method': { text: 'problem.webhookMethod', step: 'none' },
  'studio.webhook.too_large': { text: 'problem.webhookTooLarge', step: 'none' },
  [internalCode]: { text: 'problem.internal', step: 'retry' },
  [unreachableCode]: { text: 'problem.unreachable', step: 'retry' },
};

export interface DescribedProblem {
  code: string;
  /** The sentence's key, or null when only the problem's own detail can say it. */
  text: TextKey | null;
  /** Values for the sentence: the problem's details, its detail and its retry time. */
  values: Record<string, string | number>;
  step: NextStep;
  detail?: string;
  traceId?: string;
  retryAfterSeconds?: number;
  retryable: boolean;
}

export function problemOf(error: unknown): ApiErrorShape {
  if (error instanceof ApiError) return error.problem;
  if (isAbort(error)) return { status: 0, code: unreachableCode, title: 'Cancelled', retryable: true };
  return { status: 500, code: internalCode, title: error instanceof Error ? error.message : String(error), retryable: true };
}

export function describeProblem(error: unknown): DescribedProblem {
  const problem = problemOf(error);
  const known = problemMessages[problem.code];
  const values: Record<string, string | number> = { ...problem.details };
  if (problem.detail !== undefined) values.detail = problem.detail;
  if (problem.retryAfterSeconds !== undefined) values.n = problem.retryAfterSeconds;
  const described: DescribedProblem = {
    code: problem.code,
    text: known?.text ?? null,
    values,
    step: known?.step ?? (problem.retryable ? 'retry' : 'none'),
    retryable: problem.retryable,
  };
  if (problem.detail !== undefined) described.detail = problem.detail;
  if (problem.traceId !== undefined) described.traceId = problem.traceId;
  if (problem.retryAfterSeconds !== undefined) described.retryAfterSeconds = problem.retryAfterSeconds;
  return described;
}
