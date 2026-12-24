# Sessions

A session is a conversation: a sequence of runs of one agent where each run sees the turns before it. Prism-Agents keeps the session's
messages and state in its stores, so a conversation continues across requests, processes and restarts.

## Continuing a conversation

A run that names no session starts a new one, and its handle says which. The next run names it to continue:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Sessions.cs#continue -->
```csharp
// The first run starts a new session; its handle names it.
var first = await runner.StartAsync(new RunRequest
{
    Agent = "support",
    Input = [new(ChatRole.User, "Where is order 42?")],
    User = new RunPrincipal(new UserId("ann")),
}, ct);
await first.WaitAsync(ct);

// The next run continues it: the model sees the earlier turns.
var second = await runner.RunAsync(new RunRequest
{
    Agent = "support",
    Session = first.Session,
    Input = [new(ChatRole.User, "And when will it arrive?")],
    User = new RunPrincipal(new UserId("ann")),
    WhenSessionBusy = SessionBusyBehavior.Queue,
}, ct);
```

You can also give a session an identifier of your own, such as the id of the conversation in your application, and start with it:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Sessions.cs#own-id -->
```csharp
// Your own identifier, such as the conversation's id in your application (at most 64 characters).
SessionId session = SessionId.Parse("chat-7f3a9c");
```

## Rules

| Rule | What happens |
|---|---|
| One run at a time | Only one run advances a session at a time. Another start that continues it is refused with `session.busy`, which a retry can pass, unless the request says `WhenSessionBusy = SessionBusyBehavior.Queue`, in which case it waits for the first run to end |
| The session's user | A session belongs to the user who started it. Another user of the tenant may continue it only with the permission `sessions.continue_any` ([permissions](../reference/permissions.md)) |
| The session's tenant | A session belongs to one tenant, and a run of another tenant cannot see it: to that tenant it does not exist |
| Expiry | With `Prism:Agents:Sessions:Retention` set, a session can be continued only for that long after it was created; then a start is refused with `session.expired`, and retention may delete it. Without it, a session is kept until it is deleted |
| What the model sees | The session's history, shortened by the agent's [context strategy](context-and-memory.md#context-strategies) when it is too long for the window |

A session's files, such as a file a user uploaded, are files of the session that every later run can read ([files](files.md)).

## Deleting a session

A session is deleted with its messages, its state and its runs through `ITenantAdministration.DeleteSessionAsync`, or
`DELETE /sessions/{sessionId}` of [the HTTP interface](../operations/http-api.md); either needs `data.delete`. Deleting a user's data
deletes their sessions too ([retention and deletion](../security/retention-and-deletion.md)).

## See also

- [Context and memory](context-and-memory.md): what the model sees of a long session, and what it remembers across sessions.
- [Run hosts](run-hosts.md): starting, streaming and attaching to runs.
