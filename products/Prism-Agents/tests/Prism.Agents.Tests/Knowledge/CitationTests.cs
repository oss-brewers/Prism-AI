using Prism.Agents.Events;
using Prism.Agents.Knowledge;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Knowledge.SourceRegistryTests;

namespace Prism.Agents.Tests.Knowledge;

/// <summary>WP-5.7: citations (design 07, section 6.6; CTX-8) — exit criterion 4. Markers map to the passages the run was given, with the part of
/// the answer each supports; a marker that names no passage is reported invalid and removed, never made a citation; an answer with no marker
/// has none; and a streamed answer yields the same citations as the final text.</summary>
[Trait("Category", "Component")]
public sealed class CitationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly IReadOnlyList<SourceReference> Sources =
    [
        new(1, "ds", "doc-a", "A.pdf", "a", [1], null, 0.9, null),
        new(2, "ds", "doc-b", "B.pdf", "b", [2], null, 0.8, null),
    ];

    [Fact]
    public void Markers_map_to_sources_with_the_part_of_the_answer_each_supports()
    {
        const string answer = "Refunds take 30 days [1]. Gifts are refunded as credit [2][1]. Thanks!";

        var result = CitationExtractor.Extract(answer, Sources);

        result.Text.Should().Be(answer);
        result.Invalid.Should().BeEmpty();
        result.Citations.Select(c => (c.Number, answer.Substring(c.Start, c.Length), answer.Substring(c.SpanStart, c.SpanLength)))
            .Should().Equal((1, "[1]", "Refunds take 30 days"), (2, "[2]", "Gifts are refunded as credit"), (1, "[1]", "Gifts are refunded as credit [2]"));
        result.Citations[0].Source.Should().BeSameAs(Sources[0]);
    }

    [Fact]
    public void A_marker_after_the_end_of_a_sentence_supports_that_sentence()
    {
        const string answer = "First point.\nRefunds take 30 days. [2]";

        var citation = CitationExtractor.Extract(answer, Sources).Citations.Should().ContainSingle().Subject;

        answer.Substring(citation.SpanStart, citation.SpanLength).Should().Be("Refunds take 30 days.");
    }

    [Fact]
    public void An_unknown_marker_is_reported_invalid_and_removed_never_made_a_citation()
    {
        var result = CitationExtractor.Extract("It takes 30 days [7] and gifts give credit [2].", Sources);

        result.Invalid.Should().Equal(7);
        result.Text.Should().Be("It takes 30 days  and gifts give credit [2].");
        result.Citations.Should().ContainSingle().Which.Number.Should().Be(2);
        result.Text.Substring(result.Citations[0].Start, result.Citations[0].Length).Should().Be("[2]", "positions are of the answer without the invalid marker");
    }

    [Fact]
    public void An_answer_with_no_marker_has_no_citation()
    {
        CitationExtractor.Extract("Refunds take 30 days.", Sources).Citations.Should().BeEmpty();
        CitationExtractor.Extract(null, Sources).Text.Should().BeEmpty();
        CitationExtractor.Extract("x[1]", []).Invalid.Should().Equal(1);
    }

    [Fact]
    public async Task The_result_holds_the_checked_citations_and_an_output_without_invalid_markers()
    {
        await using var host = await HostAsync(a => a.AddContextProvider(new PassageProvider([Passage("a"), Passage("b")]), new ContextProviderOptions { Key = "notes" }),
            ScriptedSteps.Answer("Refunds take 30 days [1]. Not from here [9]."));

        var run = await host.RunAsync("assistant", "How long?", Ct);

        run.Output.Should().Be("Refunds take 30 days [1]. Not from here .");
        run.Result.InvalidCitations.Should().Equal(9);
        run.Result.Citations.Should().ContainSingle().Which.Source.Chunk.Should().Be("a");
        run.Result.Sources.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_run_given_no_passage_keeps_its_output_as_written_and_has_no_citation()
    {
        await using var host = await HostAsync(a => a, ScriptedSteps.Answer("Use list[0] and list[1]."));

        var run = await host.RunAsync("assistant", "Index?", Ct);

        run.Output.Should().Be("Use list[0] and list[1].");
        (run.Result.Sources.Count, run.Result.Citations.Count, run.Result.InvalidCitations.Count).Should().Be((0, 0, 0));
    }

    [Fact]
    public async Task A_streamed_answer_yields_the_same_citations_as_the_final_text()
    {
        await using var host = await HostAsync(a => a.AddContextProvider(new PassageProvider([Passage("a"), Passage("b")]), new ContextProviderOptions { Key = "notes" }),
            ScriptedSteps.Answer("Refunds take 30 days [1]. Gifts give credit [2]."));

        var streamed = new System.Text.StringBuilder();
        RunId? run = null;
        await foreach (var e in host.Runner.RunStreamingAsync(new RunRequest { Agent = "assistant", Input = [new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, "How?")] }, Ct))
        {
            run = e.Run;
            if (e is ContentDeltaEvent delta)
            {
                streamed.Append(delta.Text);
            }
        }

        var result = await (await host.Runner.AttachAsync(host.Tenant, run!.Value, Ct)).WaitAsync(Ct);
        streamed.ToString().Should().Be(result.Output);
        result.Citations.Should().HaveCount(2);
        CitationExtractor.Extract(streamed.ToString(), result.Sources).Citations.Should().Equal(result.Citations);
    }
}
