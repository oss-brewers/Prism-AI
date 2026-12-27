using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Telemetry;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Api.Tests.Telemetry;

/// <summary>
/// The content policy of the telemetry (NFR-OBS-005, design document 07, section 7.2; WP-9.8): by default no prompt,
/// completion, document text or secret reaches a span, a log record or a metric; a model call's content is recorded only
/// when the deployment allows it and the workspace has opted in, and then after redaction.
/// </summary>
[Trait("Category", "Security")]
[Collection(TelemetryDatabaseCollection.Name)]
public sealed class TelemetryContentTests(PostgresFixture server)
{
    // Words that appear nowhere but in what the test sends: the document's text and the question, which the echoing
    // model answers with, so the completion holds both.
    private const string DocumentText = "The quartermaster's ledger lists seventeen brass lanterns and a vermilion hammock.";
    private const string Question = "What colour is the quartermaster's hammock?";

    private static readonly string[] _content = ["quartermaster", "lanterns", "vermilion", "hammock"];

    [Fact]
    public async Task By_default__no_prompt_completion_document_text_or_secret_reaches_spans_logs_or_metrics()
    {
        using var metrics = new MetricCapture(TelemetryCatalog.Meters);
        await using var host = await TelemetryHost.StartAsync(server);
        using var owner = await host.OwnerAsync();
        await host.UploadAsync(owner, "ledger.txt", DocumentText);
        (await host.SettledAsync(owner)).Should().OnlyContain(status => status == "succeeded");

        var (answer, trace) = await host.AskAsync(owner, Question);
        answer.Should().Contain("hammock", "the echoing model answers with the prompt, so the completion holds the content");
        await Eventually.BecomesTrueAsync(() => host.Capture.Trace(trace).Any(IsChat), "the chat span", TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        metrics.Observe();

        var forbidden = _content.Append(ScriptedModelProvider.ValidKey).ToList();
        var ours = host.Capture.Spans.Where(span => span.TraceId == trace || Equals(span.GetTagItem(TelemetryAttributes.Workspace), host.Team)).ToList();
        ours.Should().Contain(span => IsChat(span));
        Leaks(ours.Select(TelemetryCapture.TextOf), forbidden).Should().BeEmpty("no span holds content or a secret");
        Leaks(host.Capture.Logs.Select(log => log.Text), forbidden).Should().BeEmpty("no log record holds content or a secret");
        Leaks(metrics.Texts, forbidden).Should().BeEmpty("no metric holds content or a secret");

        // A record made in a workspace says which (NFR-OBS-005).
        var logger = host.Host.App.Services.GetRequiredService<ILoggerFactory>().CreateLogger("PrismRag.Tests.Probe");
        using (WorkspaceScope.Begin(WorkspaceId.Parse(host.Team)))
        {
            logger.Log(LogLevel.Information, new EventId(1), "A record made in the workspace", null, static (state, _) => state);
        }

        host.Capture.Logs.Should().Contain(log => log.Message == "A record made in the workspace"
            && log.Attributes.Any(attribute => attribute.Key == TelemetryAttributes.Workspace && attribute.Value == host.Team));
    }

    private static bool IsChat(Activity span) => span.GetTagItem(TelemetryAttributes.GenAiOperation) as string == "chat";

    private static List<string> Leaks(IEnumerable<string> texts, IReadOnlyList<string> forbidden) =>
        [.. texts.SelectMany(text => forbidden.Where(word => text.Contains(word, StringComparison.OrdinalIgnoreCase)).Select(word => $"'{word}' in: {Shorten(text)}"))];

    private static string Shorten(string text) => text.Length <= 300 ? text : text[..300] + "…";

    /// <summary>A redactor that masks one word, for the test of redaction.</summary>
    private sealed class WordRedactor(string word) : IRedactor
    {
        public const string Mask = "[redacted]";

        public string Redact(string text, RedactionContext context) => text.Replace(word, Mask, StringComparison.OrdinalIgnoreCase);
    }
}
