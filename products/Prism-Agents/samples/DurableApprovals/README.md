# Durable approvals on Prism AI Workflow

Each run is an instance of Prism AI Workflow ([design 08, sections 3 and 4](../../../../design/Prism-Agents/design/08-run-hosting-and-human-in-the-loop.md)).
A call of `refund_order` parks the run in Prism AI Workflow's approval store, so the wait outlives the process that started it, and any
process of the deployment can decide it: a lead reads the tenant's queue (`IApprovalQueue`) and decides through `IRunControl`.

- **Needs:** nothing for the default run: Prism AI Workflow's in-memory stores, one process. PostgreSQL for the two-process run.
- **Run, in memory:** `dotnet run --project samples/DurableApprovals`: starts a run, waits until it parks, decides it from the queue.

**On PostgreSQL, in two processes.** One database holds both schemas, `prism_agents` and `prism_workflow`. Migrate them with the owner's
connection, give the runtime's login each application role, then start and decide in two processes:

```
dotnet run --project samples/DurableApprovals -- migrate --owner "Host=...;Username=postgres;Password=...;SSL Mode=VerifyFull"
psql ... -c "CREATE ROLE agents_login LOGIN PASSWORD '...' NOBYPASSRLS; GRANT prism_agents_app TO agents_login; GRANT prism_workflow_app TO agents_login;"
dotnet run --project samples/DurableApprovals -- start --connection "Host=...;Username=agents_login;Password=...;SSL Mode=VerifyFull"
dotnet run --project samples/DurableApprovals -- decide --connection "Host=...;Username=agents_login;Password=...;SSL Mode=VerifyFull"
```

The first process prints the run and stops while it waits; the second finds the request in the queue, approves it, and the run finishes
there. The stores and the migration refuse a connection that does not verify the server's certificate; for a local database with no TLS, add
`--allow-insecure-transport` to `migrate` and `--Prism:Agents:Stores:PostgreSql:AllowInsecureTransport true` to `start` and `decide`, on purpose. With no key, each process's scripted model answers its own part
of the conversation. `prism-agents migrate` does what `migrate` does here for a host that registers its composition.
