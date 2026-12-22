# Security policy

Prism-RAG holds other people's documents, credentials and conversations, so we treat a security report as the most
important thing in the queue. This page says how to report a vulnerability, what happens next, and what is in scope.

## Reporting a vulnerability

**Do not open a public issue, discussion or pull request for a vulnerability.**

Report it privately through GitHub's private vulnerability reporting: on the repository's **Security** tab, choose
**Report a vulnerability**. The report reaches the maintainers only. If you cannot use GitHub, open an issue that asks
for a private contact, without any detail of the problem, and a maintainer will reply with one.

Please include:

- the version or commit you tested, and the deployment profile (Minimal, Standard or Scale) and plugins involved;
- what an attacker needs (an account, a role, a key, network position) and what they gain;
- the steps to reproduce, with requests and payloads, or a proof of concept;
- whether you have shared the finding with anyone else.

Never include real personal data, or a credential of a deployment you do not own. Use a test tenant (see
[Penetration test](Prism-RAG/docs/operate/penetration-test.md) for how we set one up).

## What happens next

| Step | Target |
|---|---|
| We acknowledge the report | 3 working days |
| We confirm or rule out the problem, and give it a severity (CVSS 4.0) | 10 working days |
| A fix is released: critical and high | 30 days from confirmation |
| A fix is released: medium and low | the next scheduled release, at most 90 days |
| We publish a GitHub security advisory, with a CVE where one applies, and credit the reporter if they wish | with the fix |

We keep the reporter informed at each step. If a fix needs longer, we say why and agree a new date with the reporter
before the 90 days are over.

## Coordinated disclosure

We ask reporters to give us until the fix is released, or 90 days from the report, whichever comes first, before
publishing details. We will not take legal action against research that keeps to this policy: it tests only
deployments the researcher owns or is permitted to test, avoids harm to data and service, and reports what it finds to
us first.

## Supported versions

| Version | Security fixes |
|---|---|
| The latest minor release | Yes |
| The minor release before it | Critical and high fixes for six months after its successor ships |
| Older releases, pre-releases and builds from a branch | No |

The compatibility policy in [Prism-RAG/docs/deploy/upgrade.md](Prism-RAG/docs/deploy/upgrade.md) says how long a release is supported.

## In scope

- The API host, the worker, the parser host, the sandbox executor and the migrator, as built from this repository.
- The web client, the CLI and the client libraries.
- The first-party plugins under `src/Plugins`.
- The Docker Compose profiles, the Kubernetes manifests and the container images we publish.
- The build and release pipeline under `.github/workflows`.

Out of scope: vulnerabilities of a third-party service a plugin connects to (a model provider, a scanning daemon, an
object store), social engineering, denial of service by sheer volume against a deployment without the documented rate
limits, and findings that need an administrator of the platform to act against their own deployment.

## How the product is hardened

The threat model and its review are in [Prism-RAG/docs/architecture/threat-model-review.md](Prism-RAG/docs/architecture/threat-model-review.md);
what an operator does to run Prism-RAG safely is in [Prism-RAG/docs/operate/security-hardening.md](Prism-RAG/docs/operate/security-hardening.md);
where data goes is in [Prism-RAG/docs/operate/data-flow-inventory.md](Prism-RAG/docs/operate/data-flow-inventory.md).
