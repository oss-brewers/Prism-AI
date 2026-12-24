# Approvals on the in-process host

`refund_order` changes state, so each call waits for a lead's decision ([design 08, section 4](../../../../design/Prism-Agents/design/08-run-hosting-and-human-in-the-loop.md);
HIL-1 to HIL-3). The run parks with the call journalled; the reviewer reads the request with `IRunControl.GetApprovalRequestAsync` and
decides with `IRunControl.DecideAsync`, which checks `approvals.decide` through the registered `IPermissionAuthorizer`. The first call is
approved and runs; the second is rejected, and the model reads the rejection as the call's result.

- **Needs:** nothing; with no key the scripted model answers.
- **Run:** `dotnet run --project samples/Approvals`
- **A real model:** set `Prism:Gateway:Secrets:anthropic`.

The in-process host keeps a waiting run in memory, and warns so at start: a request is lost if the process stops. For approvals that must
outlive the process, see [DurableApprovals](../DurableApprovals).
