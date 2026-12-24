# The remote sandbox protocol, version 1.1

**Status:** Draft for version 1.0 of Prism-Agents · **Date:** 2026-12-24 · **Owner:** Prism-Agents (ADR-012) · **Design:** [design 10, section 8](../../../design/Prism-Agents/design/10-sandbox-and-files.md)

This document defines the protocol between a sandbox client, such as the remote provider of Prism-Agents (`PrismAI.Agents.Sandbox.Remote`), and an **executor**, a service that runs programs in sandboxes on its own machine. It is complete enough to write an executor from: an executor that follows it passes `TCK-EXECUTOR`, the conformance suite `ExecutorConformanceTests` of `PrismAI.Agents.Conformance`.

Version 1.0 is the protocol as Prism-RAG defines it. Version 1.1 extends it compatibly: every addition is optional, so a 1.1 client works with a 1.0 executor, and a 1.0 client with a 1.1 executor. The JSON examples are normative for names and shapes; the tests of the remote provider read them from this document.

## 1. Conventions

| Rule | Definition |
|---|---|
| Transport | HTTP/1.1 or HTTP/2 over TLS. Plain HTTP is for a developer's machine only |
| Base address | `{url}`, the executor's address as the operator configures it, such as `https://executor.internal:8443/`. Every route below is relative to it |
| Bodies | JSON (`application/json`, UTF-8), with members in camel case, except the bodies of the file routes, which are the file's bytes (`application/octet-stream`) |
| Unknown members | Are ignored, in requests and in answers. This is what makes every addition of 1.1 optional |
| Absent members | Take the default stated for them. `null` and absence mean the same |
| Durations and sizes | Integers: milliseconds (`…Ms`), seconds (`…Seconds`), bytes (`…Bytes`) |
| Authentication | `Authorization: Bearer <token>` on every route of sections 3 to 5. The executor compares the token in constant time and answers 401 without it, before it creates or runs anything |
| Version | A 1.1 client sends `Prism-Sandbox-Protocol: 1.1` on every request; a 1.1 executor names the version of its answer in the same header (section 2) |
| Isolation levels | `shared-kernel`, `user-space-kernel` or `virtual-machine` (design 10, section 2) |
| Names of limits | The limits a sandbox reached are named as `SandboxLimits` names them: `WallClock`, `CpuTime`, `MemoryBytes`, `Processes`, `WorkDiskBytes`, `TempDiskBytes`, `OutputBytes`, `FileBytes`, `ExecutionFileBytes`, `ExecutionFiles` |

## 2. Versions and negotiation

| Step | Rule |
|---|---|
| 1 | The client asks `GET {url}/capabilities` (section 3.2). The call has no side effect and may be retried |
| 2 | An answer of 404 means protocol 1.0: the executor reports no isolation level, so the client treats it as `shared-kernel`, applies two limits (time and memory) and names no image (design 10, section 8.3) |
| 3 | An answer with `protocolVersion` `1.1` means 1.1. A higher version of major 1, such as `1.2`, is spoken as 1.1: the client sends 1.1 and ignores what it does not know. A higher major version is spoken as 1.1 only when its `protocolVersions` lists `1.1`; otherwise the client refuses the executor |
| 4 | The client names its version in `Prism-Sandbox-Protocol` on every later request. An executor that receives no header answers a 1.0 client; since the additions are optional, a 1.1 executor may answer every client with the members of 1.1 |
| 5 | The client of Prism-Agents refuses a 1.0 executor, because every execution needs the limits that 1.0 cannot carry (SBX-6), unless the deployment sets `Prism:Agents:Sandbox:Remote:AllowProtocol10` and its minimum isolation is `shared-kernel` |

## 3. The routes of version 1.0, and their 1.1 members

### 3.1 Health

`GET {url}/health` answers 200 with the languages the executor runs when it can run code, and another status, such as 503, when it cannot.

<!-- example: health-response -->
```json
{
  "languages": ["python", "javascript"]
}
```

### 3.2 Capabilities (1.1)

`GET {url}/capabilities` answers 200 with what the executor offers. The limits are the most it grants to one execution; a request may ask for less.

<!-- example: capabilities-response -->
```json
{
  "protocolVersion": "1.1",
  "protocolVersions": ["1.0", "1.1"],
  "isolation": "user-space-kernel",
  "languages": ["python", "javascript"],
  "imageDigest": "sha256:9f2c5d0d6f0b4c1e8a7d3b2a1f0e9d8c7b6a5f4e3d2c1b0a9f8e7d6c5b4a3f2e",
  "sessions": true,
  "fileStreams": true,
  "network": { "allowList": false },
  "limits": {
    "timeoutMs": 60000,
    "memoryBytes": 536870912,
    "cpuCount": 1,
    "cpuTimeMs": 60000,
    "processes": 64,
    "diskBytes": 268435456,
    "tempDiskBytes": 67108864,
    "outputBytes": 1048576,
    "fileBytes": 16777216,
    "executionFileBytes": 67108864,
    "executionFiles": 64
  },
  "maxIdleSeconds": 3600
}
```

| Member | Meaning |
|---|---|
| `protocolVersion` | The highest version the executor speaks |
| `protocolVersions` | Every version it speaks. Optional; when absent, every version from 1.0 to `protocolVersion` |
| `isolation` | The level of its sandboxes, as its own probe established it, not as configured. Absent means `shared-kernel`. A client takes it as a claim: an operator lists how far each executor is trusted (`Prism:Agents:Sandbox:Remote:TrustedIsolation`) |
| `languages` | The languages it runs, in lower case |
| `imageDigest` | The digest of its image, where it knows one before it makes a sandbox; each answer of section 3.3 names the image that ran |
| `sessions` | Whether it keeps a sandbox for a session between requests (section 4) |
| `fileStreams` | Whether the file routes of section 5 are offered. Only with `sessions` |
| `network.allowList` | Whether it can enforce a list of destinations. When false, a request with a list is refused with 422 |
| `limits` | The most it grants. `diskBytes` is the work folder, `tempDiskBytes` the temporary folder, `fileBytes` one file in or out, `executionFileBytes` and `executionFiles` the files of one execution |
| `maxIdleSeconds` | The longest idle limit it keeps a session for; a longer request is shortened to it |

### 3.3 Execute

`POST {url}/execute` runs one program and answers when it has ended. The executor creates nothing before the request is authenticated and checked. An execution is not safe to repeat, so a client never sends the same request twice.

<!-- example: execute-request -->
```json
{
  "language": "python",
  "code": "def main(value):\n    return value * 2\n",
  "inputs": { "value": 21 },
  "files": [ { "name": "in.txt", "content": "ZG9uZQ==" } ],
  "timeoutMs": 30000,
  "memoryBytes": 268435456,
  "allowNetwork": false,
  "limits": {
    "cpuCount": 1,
    "cpuTimeMs": 30000,
    "processes": 32,
    "diskBytes": 134217728,
    "tempDiskBytes": 33554432,
    "outputBytes": 65536,
    "fileBytes": 8388608,
    "executionFileBytes": 33554432,
    "executionFiles": 16
  },
  "network": { "mode": "none", "destinations": [] },
  "session": { "id": "4c1d7a52e0b9f3a8c6d2e1f0a9b8c7d6e5f4a3b2c1d0e9f8a7b6c5d4e3f2a1b0", "idleSeconds": 600 },
  "minimumIsolation": "shared-kernel"
}
```

| Member | Version | Meaning |
|---|---|---|
| `language` | 1.0 | One of the executor's languages. Required |
| `code` | 1.0 | The program. Required. It arrives as a file of the work folder, with the inputs as a JSON file beside it; a program that defines `main` is called with the inputs as named arguments, and what it returns is the result |
| `inputs` | 1.0 | Named inputs, each any JSON value. Default: none |
| `files` | 1.0 | Files to place in the work folder before the program runs, each a plain name and its bytes in base64. Default: none |
| `timeoutMs` | 1.0 | The wall-clock limit. Default: the executor's |
| `memoryBytes` | 1.0 | The memory limit, swap included. Default: the executor's |
| `allowNetwork` | 1.0 | False unless `network.mode` is `allowList`. A 1.1 executor ignores it when `network` is present |
| `limits` | 1.1 | The other limits of design 10, section 4. A member that is absent is the executor's most |
| `network` | 1.1 | `mode` is `none` or `allowList`; `destinations` are `host:port`, an IPv6 address in brackets |
| `session` | 1.1 | The session's id and how long its sandbox may stay idle (section 4). Absent: a sandbox for this request alone, destroyed after it |
| `minimumIsolation` | 1.1 | The level the sandbox must have. An executor whose level is lower refuses with 422, control `isolation` |

<!-- example: execute-response -->
```json
{
  "exitCode": 0,
  "stdout": "",
  "stderr": "",
  "result": 42,
  "files": [ { "name": "out.txt", "content": "ZG9uZQ==" } ],
  "durationMs": 412,
  "timedOut": false,
  "isolation": "user-space-kernel",
  "imageDigest": "sha256:9f2c5d0d6f0b4c1e8a7d3b2a1f0e9d8c7b6a5f4e3d2c1b0a9f8e7d6c5b4a3f2e",
  "limitsApplied": {
    "timeoutMs": 30000,
    "memoryBytes": 268435456,
    "cpuCount": 1,
    "cpuTimeMs": 30000,
    "processes": 32,
    "diskBytes": 134217728,
    "tempDiskBytes": 33554432,
    "outputBytes": 65536,
    "fileBytes": 8388608,
    "executionFileBytes": 33554432,
    "executionFiles": 16
  },
  "limitsReached": [],
  "outputTruncated": false,
  "sessionReset": false,
  "outputFiles": [ { "name": "out.txt", "length": 4 } ]
}
```

| Member | Version | Meaning |
|---|---|---|
| `exitCode` | 1.0 | The program's exit code. A program that fails is an answer of 200 with its exit code, not an error |
| `stdout`, `stderr` | 1.0 | The two streams, each cut at `limits.outputBytes`; the executor goes on reading and discarding the rest |
| `result` | 1.0 | What `main` returned, as JSON; `null` when the program defines none |
| `files` | 1.0 | The files of the work folder after the execution, inline in base64. Present when the request named no `session`, or the executor does not offer `fileStreams`; otherwise absent, and the files are read with section 5 |
| `durationMs` | 1.0 | How long the program ran |
| `timedOut` | 1.0 | Whether it was stopped at the wall-clock limit |
| `isolation` | 1.1 | The level of the sandbox that ran, as established for it |
| `imageDigest` | 1.1 | The digest of the image that ran |
| `limitsApplied` | 1.1 | The limits that were in effect, the time and memory limits among them |
| `limitsReached` | 1.1 | The limits the execution reached, named as in section 1 |
| `outputTruncated` | 1.1 | Whether a stream was cut |
| `sessionReset` | 1.1 | Whether what earlier executions of the session kept in memory was lost before this one ran; the files remain |
| `outputFiles` | 1.1 | The files of the work folder, each with its relative name and length |

## 4. Sessions (1.1)

A session keeps one sandbox between requests, so that what a program defined and the files it wrote are there for the next one. An executor that offers `sessions` keeps it for the caller and the session id, for at most `idleSeconds` without a request and never beyond its own limits, then destroys it with its files.

| Rule | Definition |
|---|---|
| The id | From 1 to 64 characters of letters, digits, `-` and `_`. The client of Prism-Agents sends the SHA-256, in lower-case hexadecimal, of the tenant and the session joined by a line feed, so that an executor never learns either, and no two tenants share an id |
| The key | The authenticated caller and the id. A session of one caller is never reached with another caller's token |
| One spec | A session is opened, or its kept sandbox returned, with a language, limits and a network; a request whose spec differs gets a new sandbox, and its answer says `sessionReset` |
| Concurrency | The executor runs one request of a session at a time, in the order received |

### 4.1 Open a session

`POST {url}/sessions/{id}` makes the session's sandbox, or returns the one kept, and says which. Its body is the spec of section 3.3 without `code`, `inputs`, `files` and `session`, with the idle limit beside it.

<!-- example: open-session-request -->
```json
{
  "language": "python",
  "timeoutMs": 30000,
  "memoryBytes": 268435456,
  "limits": { "cpuCount": 1, "cpuTimeMs": 30000, "processes": 32, "diskBytes": 134217728, "outputBytes": 65536 },
  "network": { "mode": "none", "destinations": [] },
  "idleSeconds": 600,
  "minimumIsolation": "shared-kernel"
}
```

<!-- example: open-session-response -->
```json
{
  "isNew": true,
  "isolation": "user-space-kernel",
  "imageDigest": "sha256:9f2c5d0d6f0b4c1e8a7d3b2a1f0e9d8c7b6a5f4e3d2c1b0a9f8e7d6c5b4a3f2e",
  "limitsApplied": { "timeoutMs": 30000, "memoryBytes": 268435456, "cpuCount": 1, "cpuTimeMs": 30000, "processes": 32, "diskBytes": 134217728, "tempDiskBytes": 67108864, "outputBytes": 65536, "fileBytes": 16777216, "executionFileBytes": 67108864, "executionFiles": 64 },
  "idleSeconds": 600
}
```

An execution with the same `session.id` runs in that sandbox. An execution that names a session that is not open opens it with the execution's own spec.

### 4.2 End a session

`DELETE {url}/sessions/{id}` destroys the session's sandbox with its files, at once or, while a request of the session runs, when it ends. It answers 200 whether or not the session was open.

<!-- example: end-session-response -->
```json
{
  "ended": true
}
```

## 5. Files of a session (1.1, `fileStreams`)

| Route | Body | Answer |
|---|---|---|
| `PUT {url}/sessions/{id}/files/{name}` | The file's bytes, with `Content-Length` | 204 when the file is in the work folder. 413 above `limits.fileBytes` |
| `GET {url}/sessions/{id}/files` | — | 200 with the files of the work folder |
| `GET {url}/sessions/{id}/files/{name}` | — | 200 with the file's bytes. 404 when there is no such file |

`{name}` is a path relative to the work folder, its segments separated by `/` and each escaped as a URI segment. A name that is empty, absolute, holds `..`, `.`, `\` or a control character, or reaches through a link, is refused with 400. A session that is not open is answered 404 with the code `session_unknown`.

<!-- example: list-files-response -->
```json
{
  "files": [ { "name": "out.txt", "length": 4 }, { "name": "charts/sales.png", "length": 20412 } ]
}
```

## 6. Errors

Every error answer has a JSON body with `error`, a message that names no credential and no content; a 1.1 executor adds `code`, and `control` where a control is missing.

<!-- example: error-response -->
```json
{
  "error": "The executor grants at most 64 processes; 128 were asked for.",
  "code": "control_unavailable",
  "control": "limits.processes"
}
```

| Status | `code` | When | What has happened |
|---|---|---|---|
| 400 | `invalid_request` | The body is not JSON of the route's shape, a member has the wrong type, a name or an id is not valid | Nothing |
| 400 | `language_unsupported` | The language is not one of the executor's | Nothing |
| 401 | `unauthenticated` | No token, or a token the executor does not know | Nothing |
| 404 | `session_unknown`, `file_not_found` | The session is not open; the file does not exist | Nothing |
| 413 | `limit_exceeded` | A file above `limits.fileBytes`, or the files of a request above `executionFileBytes` or `executionFiles` | Nothing |
| 422 | `control_unavailable` | The request needs what the executor cannot do: a limit above its most (`limits.<name>`, `timeoutMs`, `memoryBytes`), a network list (`network.allowList`), sessions (`sessions`), a level (`isolation`) | Nothing |
| 429 | `busy` | The executor is at its limit of simultaneous sandboxes and its queue is full or the wait ran out, or its container provider holds its most sandboxes for the caller or in all, every one in use (`MaxSandboxesPerTenant`, `MaxSandboxes`). `Retry-After` gives the seconds to wait | Nothing: a client may try again |
| 503 | `unavailable` | The executor cannot reach its container engine | Nothing |
| 500 | `failed` | The executor failed during the execution | The program may have run |

A client never retries `POST /execute`: not after a 500, not after a connection lost once the request was sent, and not after its own timeout, the wall-clock limit and a margin. It may retry an execution answered 429 or 503, and a connection that was refused before the request was sent, because then nothing ran.

## 7. What a client must refuse before it sends

| Request | Refused with |
|---|---|
| A language the executor does not list | A `PermanentPortException`, as by every provider: no retry changes it |
| A limit above the executor's `limits` | `sandbox.control_unavailable`, the limit named |
| A network list when `network.allowList` is false, or the executor speaks 1.0 | `sandbox.control_unavailable`, `network.allowList` |
| A minimum level above the executor's, as trusted | `sandbox.isolation_too_low` |
| Any execution on a 1.0 executor, unless allowed on purpose | `sandbox.control_unavailable`, `protocol` |

## 8. An executor

The executor of Prism-Agents, `Prism.Agents.Sandbox.Executor` (design 10, section 9), runs every request through the container provider on its own machine. Its settings are under `Prism:Agents:Sandbox:Executor`.

| Setting | Meaning |
|---|---|
| `Callers` | The callers it accepts, each a `Name` and a `Token`. The name separates the callers' sessions; no caller reaches another's |
| `MaxConcurrentSandboxes` | Sandboxes in use at once. Default: 4. The sandboxes kept for sessions, in use or not, are bounded by the container provider's `Prism:Agents:Sandbox:Container:MaxSandboxes` (32) and, for each caller, `MaxSandboxesPerTenant` (8): the caller's session unused the longest gives way first, and when every one is in use the answer is 429 |
| `MaxQueue`, `QueueTimeout` | How many requests may wait for a sandbox, queued fairly by caller, and for how long, before the answer is 429. Defaults: 16, 10 seconds |
| `Limits` | The most it grants, as `Prism:Agents:Sandbox:Limits`. Default: design 10, section 4 |
| `AllowNetwork` | Whether a network list may be enforced, by the container provider's egress proxy. Default: false |
| `MaxIdle` | The longest idle limit of a session. Default: one hour |

Besides the protocol it serves `GET /healthz/live` and `GET /healthz/ready`, without a token, for the platform that runs it: ready is false while the container engine cannot be reached. It refuses to start outside the `Development` environment with no caller configured. Its metrics are on the meter `Prism.Agents.Sandbox.Executor`: `prism.agents.sandbox.executor.in_use`, `prism.agents.sandbox.executor.queue_time` and `prism.agents.sandbox.executor.executions` by outcome. The image and its deployment are described in [`images/executor`](../images/executor/README.md).
