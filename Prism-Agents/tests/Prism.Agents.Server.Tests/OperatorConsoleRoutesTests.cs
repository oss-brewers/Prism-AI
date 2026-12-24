using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using static Prism.Agents.Server.Tests.ServerRig;

namespace Prism.Agents.Server.Tests;

/// <summary>WP-8.11, <c>OperatorConsoleRoutesTests</c> (design 11, section 9.1; DX-6): the two routes the operator console needs beside those of
/// WP-8.4. <c>GET /runs/{runId}/pending</c> says what a parked run waits for: an approval with its terms and no argument, a question with its schema
/// and expiry; nothing once it has ended. <c>GET /runs/{runId}/files</c> lists the records of the run's files only. Neither finds a run of another
/// tenant. Their permissions are rows of the authorisation matrix, which <see cref="AuthorizationMatrixTests"/> checks.</summary>
[Trait("Category", "Component")]
public sealed class OperatorConsoleRoutesTests
{
    private static ScriptedResponse[] Refund => [ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")];

    private static ScriptedResponse[] Question => [ScriptedSteps.ToolCall("ask_user", new
    {
        question = "Which order do you mean?",
        answer_schema = new { type = "object", properties = new { order = new { type = "string" } }, required = new[] { "order" } },
    }, "q1"), ScriptedSteps.Answer("Thanks.")];

    [Fact]
    public async Task A_run_that_waits_for_approval_names_the_request_with_its_terms_and_no_argument()
    {
        await using var rig = await StartAsync(Refund);
        var run = await rig.StartRunAsync();
        var waiting = (await rig.WaitForAsync(run, RunStatus.WaitingForApproval)).Pending.Single();
        using var client = rig.Client("user:ops", permissions: [Permissions.RunsRead]);

        var body = await client.GetFromJsonAsync<JsonElement>($"{Prefix}/runs/{run}/pending", Ct);

        var item = body.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        item.GetProperty("requestId").GetString().Should().Be(waiting.RequestId);
        item.GetProperty("kind").GetString().Should().Be("approval");
        item.GetProperty("tool").GetString().Should().Be("refund_order");
        var terms = item.GetProperty("approval");
        terms.GetProperty("subject").GetString().Should().Be("tool:refund_order");
        terms.GetProperty("approvers").GetProperty("assignees").EnumerateArray().Select(a => a.GetString()).Should().Equal("user:lead");
        terms.TryGetProperty("expiresAt", out _).Should().BeTrue();
        body.GetRawText().Should().NotContain("\"42\"", "the pending request carries the terms, never the arguments");
    }

    [Fact]
    public async Task A_run_that_waits_for_an_answer_names_its_question_and_the_schema_of_the_answer_and_nothing_once_it_has_ended()
    {
        await using var rig = await StartAsync(Question);
        var run = await rig.StartRunAsync();
        var waiting = (await rig.WaitForAsync(run, RunStatus.WaitingForInput)).Pending.Single();
        using var client = rig.Client("user:ops", permissions: [Permissions.RunsRead, Permissions.RunsAnswer]);

        var body = await client.GetFromJsonAsync<JsonElement>($"{Prefix}/runs/{run}/pending", Ct);
        var item = body.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        using var answered = await client.PostAsJsonAsync($"{Prefix}/runs/{run}/inputs/{Uri.EscapeDataString(waiting.RequestId)}", new { answer = new { order = "42" } }, Ct);
        await rig.WaitForAsync(run, RunStatus.Completed);
        var after = await client.GetFromJsonAsync<JsonElement>($"{Prefix}/runs/{run}/pending", Ct);

        item.GetProperty("kind").GetString().Should().Be("input");
        item.GetProperty("question").GetString().Should().Be("Which order do you mean?");
        item.GetProperty("answerSchema").GetProperty("required").EnumerateArray().Select(r => r.GetString()).Should().Equal("order");
        answered.StatusCode.Should().Be(HttpStatusCode.NoContent, await answered.Content.ReadAsStringAsync(Ct));
        after.GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task The_files_of_a_run_are_listed_without_the_files_of_another_run()
    {
        await using var rig = await StartAsync();
        var run = await rig.CreateRunAsync(Acme);
        var other = await rig.CreateRunAsync(Acme);
        var files = rig.Services.GetRequiredService<IFileStore>();
        var report = await files.WriteAsync(Acme, new NewFile { Name = "report.csv", MediaType = "text/csv", Run = run.Id, CreatedAt = rig.Time.GetUtcNow() },
            new MemoryStream(Encoding.UTF8.GetBytes("order,status\n42,shipped\n")), Ct);
        await files.WriteAsync(Acme, new NewFile { Name = "other.csv", MediaType = "text/csv", Run = other.Id, CreatedAt = rig.Time.GetUtcNow() },
            new MemoryStream(Encoding.UTF8.GetBytes("x")), Ct);
        using var client = rig.Client(permissions: [Permissions.RunsReadContent]);

        var page = await client.GetFromJsonAsync<JsonElement>($"{Prefix}/runs/{run.Id}/files?limit=10", Ct);
        using var invalid = await client.GetAsync($"{Prefix}/runs/{run.Id}/files?limit=0", Ct);

        var item = page.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        item.GetProperty("id").GetString().Should().Be(report.Id.Value);
        item.GetProperty("name").GetString().Should().Be("report.csv");
        item.GetProperty("mediaType").GetString().Should().Be("text/csv");
        item.GetProperty("sizeBytes").GetInt64().Should().Be(report.SizeBytes);
        item.GetProperty("sha256").GetString().Should().Be(report.Sha256);
        await ServerEndpointsTests.ShouldBeProblemAsync(invalid, HttpStatusCode.BadRequest, AgentErrorCodes.RequestInvalid);
    }

    [Fact]
    public async Task Neither_route_finds_a_run_of_another_tenant_whatever_the_caller_may_do()
    {
        await using var rig = await StartAsync();
        var theirs = await rig.CreateRunAsync(Globex);
        using var client = rig.Client(permissions: [.. All, Permissions.RunsReadContent]);

        using var pending = await client.GetAsync($"{Prefix}/runs/{theirs.Id}/pending", Ct);
        using var listed = await client.GetAsync($"{Prefix}/runs/{theirs.Id}/files", Ct);

        await ServerEndpointsTests.ShouldBeProblemAsync(pending, HttpStatusCode.NotFound, AgentErrorCodes.RunNotFound);
        await ServerEndpointsTests.ShouldBeProblemAsync(listed, HttpStatusCode.NotFound, AgentErrorCodes.RunNotFound);
    }
}
