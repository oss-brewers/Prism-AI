# Security policy of Prism-Agents

This policy covers the Prism-Agents packages (`PrismAI.Agents.*`), the sandbox executor service and its image, and the default sandbox image built from `images/sandbox` (NFR-SEC-5).

## Reporting a vulnerability

Report a vulnerability privately. Do not open a public issue, discussion or pull request for it.

- Use the repository's private vulnerability reporting: on the repository's **Security** tab, choose **Report a vulnerability**. Only the maintainers see the report.
- Say which package or image, and which version, the report concerns. Say how to reproduce it, what an attacker gains, and what configuration it needs (for example multi-tenant or single-tenant, the sandbox runtime, the run host).
- Do not include a real credential, a real tenant's data or personal data. A fixture that shows the problem is enough.

Testing against a deployment you do not operate is not authorised by this policy.

## What we do with a report

| Step | Target |
|---|---|
| Acknowledge the report | Within 3 working days |
| First assessment: whether it is a vulnerability, its severity (CVSS 4.0) and the versions affected | Within 10 working days |
| A fix or a mitigation for a critical or high finding | Within 30 days of the assessment |
| A fix for a medium or low finding | In the next minor release |
| A security advisory with a CVE where one applies, after the fix is released | With the release that fixes it |

We tell the reporter at each step, and credit them in the advisory unless they ask us not to. If a finding is being exploited, we may publish a mitigation before the fix.

## Supported versions

| Version | Supported with security fixes |
|---|---|
| 1.x, the latest minor release | Yes |
| 1.x, the minor release before it | Yes, for six months after the next minor release |
| Pre-releases (`1.0.0-alpha.*`, `1.0.0-rc.*`) | No: upgrade to the release |

The sandbox images are supported by the digest a supported release names. A fix to an image is a new digest written into a patch release.

## What is in scope

- Tenant isolation: one tenant reading or changing another's data, runs, approvals, files or audit trail (design 09, section 4).
- The sandbox: code a model wrote reaching the host, another tenant, the network or a credential, or outlasting its limits (design 10).
- The outbound guard: a request reaching a private, loopback, link-local or metadata address, or a redirect that does (design 06, section 8).
- Approvals: a decision taken by someone who may not take it, or after the request expired (design 08, section 4).
- The audit trail: a change, a removal or an insertion that verification does not find (design 09, section 8).
- A credential or content reaching a log, a span, an event, a checkpoint or an export where the design says it must not (design 09, sections 7 and 9).

The threat model is design 09, section 12. The latest review of the built system against it is [the security review record](../../design/Prism-Agents/implementation/records/wp-9.4-security-review.md).

## What is out of scope

- A model following instructions it was given in its input, where no tool, approval or guardrail was bypassed. Prompt injection that reaches a tool the agent was not given, or runs a call that needed approval, is in scope.
- A kernel vulnerability exploited from a sandbox that runs at the shared-kernel level, which the documentation states as the limit of that level ([sandbox isolation levels](docs/security/sandbox-isolation-levels.md)). Report it to the kernel's maintainers. A deployment that needs more runs gVisor or Kata Containers.
- Vulnerabilities in Prism Gateway, Prism AI Workflow or Prism-RAG. Report them under those components' own policies.
