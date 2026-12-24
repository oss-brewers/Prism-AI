using System.Globalization;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Cli;

/// <summary>Who runs a command that acts for a person (WP-8.5): the operator, as the host's authoriser and the audit trail know them.</summary>
internal static class CliOperator
{
    /// <summary>The environment variable that names the operator when <c>--operator</c> is not given.</summary>
    public const string Variable = "PRISM_AGENTS_OPERATOR";

    /// <summary>The claim that says the principal is an operator at the command-line tool.</summary>
    public const string ToolClaim = "prism_agents_tool";

    public static CliOption Option { get; } = new("operator", $"Who runs the command, as the host's authoriser and the audit trail know them; the environment variable {Variable} when not given.");

    /// <summary>The operator as a principal: the subject, the name identifier and the name are the operator's identifier.</summary>
    /// <exception cref="CliUsageException">No operator is named.</exception>
    public static ClaimsPrincipal Principal(CliHost host, CliArguments arguments, string why)
    {
        var id = arguments.Value("operator") ?? (host.Environment.TryGetValue(Variable, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null)
            ?? throw new CliUsageException($"'--operator' is required: {why}. It may also be given in the environment variable {Variable}.");
        return new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("sub", id), new Claim(ClaimTypes.NameIdentifier, id), new Claim(ClaimTypes.Name, id), new Claim(ToolClaim, "prism-agents-cli")], "prism-agents-cli"));
    }
}

/// <summary><c>prism-agents trace &lt;run&gt;</c> (DX-5, OBS-6; design 11, sections 6 and 10; WP-8.5): prints a run's timeline from the stores:
/// the run, each step with its model, usage and finish, each tool call with its verdict, approval, state and failure, and the run's end. No
/// content is printed (no output, response, arguments or result) unless <c>--content</c> is given and the host's authoriser grants the operator
/// <c>runs.read_content</c> on the run; the content is then read through <see cref="IRunReader"/>, which checks and audits as for any caller. With
/// <c>--step</c>, the step alone, and with <c>--content</c> the request the model was sent, rebuilt by <c>IRunReader.ReconstructStepAsync</c>
/// (WP-8.3).</summary>
internal static class TraceCommand
{
    public static CliCommand Command { get; } = new("trace", "Prints a run's steps, tool calls, approvals and end from the stores; content only with --content and the permission.",
    [
        new("run", "The run, also given as the word after trace."),
        new("tenant", "The tenant of the run."),
        new("step", "Prints this step alone, from 0; with --content, the request the model was sent at it, rebuilt from the journal."),
        new("content", "Prints the content too: the output, the responses, the arguments and the results. Needs runs.read_content for the operator.", TakesValue: false),
        CliOperator.Option,
        .. ComposedServices.Options,
    ], RunAsync)
    { Positional = "run" };

    private static async Task<CliResult> RunAsync(CliHost host, CliArguments arguments, CancellationToken ct)
    {
        var runText = arguments.Required("run", "the run to trace, as in prism-agents trace <run>");
        if (!RunId.TryParse(runText, out var run))
        {
            throw new CliUsageException($"'{runText}' is not a run identifier.");
        }

        var tenant = ContentRekeyCommand.TenantOf(arguments);
        var step = (int?)arguments.Number("step", minimum: 0);
        var content = arguments.Has("content");
        var caller = content ? CliOperator.Principal(host, arguments, "content is read for an operator whom the host's authoriser grants runs.read_content") : null;
        await using var composed = ComposedServices.Create(host, arguments, configure: agents => agents.UseTenantResolver(TenantResolvers.SingleTenant(tenant)));
        var services = composed.Services;
        if (composed.HostName is null && services.GetService<PostgreSqlStores>() is null)
        {
            throw new CliUsageException("trace reads the run from the stores: give --connection, a configuration with Prism:Agents:Stores:PostgreSql, or the host's assembly with --host.");
        }

        var record = await services.GetRequiredService<IRunStore>().GetAsync(tenant, run, ct);
        if (record is null)
        {
            return new CliResult(PrismAgentsCli.Failure, new JsonObject { ["run"] = run.Value, ["tenant"] = tenant.Value, ["found"] = false },
                [$"The tenant '{tenant}' has no run '{run}'."]);
        }

        IReadOnlyList<StepRecord> steps;
        object? reconstruction = null;
        if (caller is not null)
        {
            if (!await services.GetRequiredService<IPermissionAuthorizer>().IsGrantedAsync(caller, tenant, Permissions.RunsReadContent, ResourceRef.Run(run), ct))
            {
                return new CliResult(PrismAgentsCli.Failure, new JsonObject { ["run"] = run.Value, ["tenant"] = tenant.Value, ["content"] = false },
                    [$"The host's authoriser does not grant the operator '{caller.FindFirst("sub")!.Value}' {Permissions.RunsReadContent} on the run: no content is printed. Run trace without --content."]);
            }

            var reader = services.GetRequiredService<IRunReader>();
            record = await reader.GetAsync(caller, run, ct) ?? record;
            steps = await reader.ReadStepsAsync(caller, run, ct);
            if (step is { } index)
            {
                reconstruction = await TraceReconstruction.ReadAsync(reader, caller, run, index, ct);
            }
        }
        else
        {
            steps = await ReadStepsAsync(services.GetRequiredService<IStepJournal>(), record, ct);
        }

        if (step is { } only)
        {
            steps = [.. steps.Where(s => s.Index == only)];
            if (steps.Count == 0)
            {
                return new CliResult(PrismAgentsCli.Failure, new JsonObject { ["run"] = run.Value, ["step"] = only, ["found"] = false },
                    [string.Create(CultureInfo.InvariantCulture, $"The run '{run}' has no recorded step {only}.")]);
            }
        }

        return new CliResult(PrismAgentsCli.Success, Json(record, steps, content, reconstruction), Text(record, steps, content, step is null, reconstruction));
    }

    private static async Task<IReadOnlyList<StepRecord>> ReadStepsAsync(IStepJournal journal, RunRecord record, CancellationToken ct)
    {
        var steps = new List<StepRecord>();
        for (var index = 0; index <= record.NextStep; index++)
        {
            if ((await journal.ReadAsync(record.Tenant, record.Id, index, ct)).Step is not { } step)
            {
                break;
            }

            steps.Add(step);
        }

        return steps;
    }

    private static JsonObject Json(RunRecord record, IReadOnlyList<StepRecord> steps, bool content, object? reconstruction)
    {
        var json = new JsonObject
        {
            ["run"] = record.Id.Value,
            ["tenant"] = record.Tenant.Value,
            ["agent"] = record.AgentName,
            ["agentVersion"] = record.AgentVersion,
            ["configHash"] = record.ConfigHash,
            ["status"] = record.Status.ToString(),
            ["endReason"] = record.EndReason?.ToString(),
            ["error"] = record.Error is { } error ? new JsonObject { ["code"] = error.Code, ["message"] = error.Message } : null,
            ["stepCount"] = record.StepCount,
            ["inputTokens"] = record.InputTokens,
            ["outputTokens"] = record.OutputTokens,
            ["cost"] = record.Cost,
            ["currency"] = record.Currency,
            ["createdAt"] = record.CreatedAt,
            ["finishedAt"] = record.FinishedAt,
            ["content"] = content,
            ["steps"] = new JsonArray([.. steps.Select(s => (JsonNode)Step(s, content))]),
        };
        if (content)
        {
            json["output"] = record.Output;
        }

        if (reconstruction is not null)
        {
            json["reconstruction"] = TraceReconstruction.Json(reconstruction);
        }

        return json;
    }

    private static JsonObject Step(StepRecord step, bool content)
    {
        var json = new JsonObject
        {
            ["index"] = step.Index,
            ["state"] = step.State.ToString(),
            ["agent"] = step.Response.AgentName,
            ["model"] = step.Response.Model,
            ["finishReason"] = step.Response.FinishReason,
            ["inputTokens"] = step.Response.Usage.InputTokens,
            ["outputTokens"] = step.Response.Usage.OutputTokens,
            ["attempts"] = step.Response.Attempts,
            ["failedOver"] = step.Response.FailedOver,
            ["respondedAt"] = step.Response.RespondedAt,
            ["committedAt"] = step.CommittedAt,
            ["calls"] = new JsonArray([.. step.Calls.Select(c => (JsonNode)Call(c, content))]),
        };
        if (content)
        {
            json["response"] = JsonNode.Parse(step.Response.Response.GetRawText());
        }

        return json;
    }

    private static JsonObject Call(ToolCallView call, bool content)
    {
        var json = new JsonObject
        {
            ["callId"] = call.CallId,
            ["tool"] = call.Tool,
            ["risk"] = call.Risk.ToString(),
            ["origin"] = call.Origin.ToString(),
            ["verdict"] = call.Verdict.ToString(),
            ["verdictReason"] = call.VerdictReason,
            ["decision"] = call.Decision?.ToString(),
            ["decidedBy"] = call.DecidedBy,
            ["state"] = call.State.ToString(),
            ["attempts"] = call.Attempts,
            ["errorCode"] = call.ErrorCode,
            ["argumentsSha256"] = call.ArgumentsSha256,
            ["resultSha256"] = call.ResultSha256,
            ["startedAt"] = call.StartedAt,
            ["completedAt"] = call.CompletedAt,
        };
        if (content)
        {
            json["arguments"] = JsonNode.Parse(call.Arguments.GetRawText());
            json["result"] = call.Result is { } result ? JsonNode.Parse(result.GetRawText()) : null;
        }

        return json;
    }

    private static List<string> Text(RunRecord record, IReadOnlyList<StepRecord> steps, bool content, bool whole, object? reconstruction)
    {
        var text = new List<string>
        {
            $"Run {record.Id} of the agent {record.AgentName} (version {record.AgentVersion}, hash {record.ConfigHash[..Math.Min(12, record.ConfigHash.Length)]}), tenant {record.Tenant}",
            string.Create(CultureInfo.InvariantCulture,
                $"  {record.Status}{(record.EndReason is { } reason ? $", ended {reason}" : string.Empty)}; {record.StepCount} step(s); {record.InputTokens} input and {record.OutputTokens} output tokens{(record.Cost is { } cost ? $"; cost {cost} {record.Currency}" : string.Empty)}"),
        };
        if (record.Error is { } error)
        {
            text.Add($"  error {error.Code}: {error.Message}");
        }

        foreach (var step in steps)
        {
            var usage = step.Response.Usage;
            text.Add(string.Create(CultureInfo.InvariantCulture,
                $"Step {step.Index} ({step.State}): {step.Response.Model ?? "(model unknown)"}, {usage.InputTokens} in / {usage.OutputTokens} out, finish {step.Response.FinishReason ?? "-"}{(step.Response.Attempts > 1 ? $", {step.Response.Attempts} attempts" : string.Empty)}{(step.Response.FailedOver ? ", failed over" : string.Empty)}"));
            if (content)
            {
                text.Add($"    response: {step.Response.Response.GetRawText()}");
            }

            foreach (var call in step.Calls)
            {
                var decision = call.Decision is { } d ? $", {d} by {call.DecidedBy ?? "?"}" : string.Empty;
                text.Add(string.Create(CultureInfo.InvariantCulture,
                    $"  call {call.CallId} {call.Tool} [{call.Risk}, {call.Origin}]: {call.Verdict}{decision}; {call.State}, {call.Attempts} attempt(s){(call.ErrorCode is { } code ? $", error {code}" : string.Empty)}"));
                if (content)
                {
                    text.Add($"    arguments: {call.Arguments.GetRawText()}");
                    text.Add($"    result: {(call.Result is { } result ? result.GetRawText() : "(none)")}");
                }
            }
        }

        if (whole)
        {
            text.Add(content ? $"Output: {record.Output ?? "(none)"}" : "Content is not shown: give --content, with an operator granted runs.read_content.");
        }

        if (reconstruction is not null)
        {
            text.AddRange(TraceReconstruction.Text(reconstruction));
        }

        return text;
    }
}
