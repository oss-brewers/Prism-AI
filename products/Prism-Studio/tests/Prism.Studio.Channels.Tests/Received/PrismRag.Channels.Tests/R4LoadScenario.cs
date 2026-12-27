using PrismRag.Abstractions.Operations;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Channels.Tests;

/// <summary>
/// The channel fan-in of the R4 load scenario (WP-8.11): 1,000 conversations of one channel, each sent a message at once,
/// are each answered once by the assistant within the budget, with no conversation answered twice or left out. The
/// burst comes from one address to one webhook, so the scenario raises <c>ratelimit.webhook_per_minute</c> above it, as
/// an operator whose platform sends such bursts does (docs/operate/deployment-profiles.md, "Sizing"); the default of 120
/// a minute would refuse all but the first 120.
/// </summary>
[Trait("Category", "Perf")]
public sealed class R4LoadScenario(ChannelsApiHost host) : IClassFixture<ChannelsApiHost>
{
    /// <summary>The conversations.</summary>
    public const int Conversations = 1_000;

    private static readonly TimeSpan _budget = TimeSpan.FromMinutes(5);

    [Fact]
    public async Task A_fan_in_of_1000_concurrent_conversations__is_answered_once_each_within_its_budget()
    {
        var settings = host.Host.App.Services.GetRequiredService<ISettings>();
        await settings.SetAsync(ApiSettings.WebhookPerMinute, Conversations * 2, null, TestContext.Current.CancellationToken);
        try
        {
            await FanInAsync();
        }
        finally
        {
            await settings.SetAsync(ApiSettings.WebhookPerMinute, ApiSettings.WebhookPerMinute.Default, null, TestContext.Current.CancellationToken);
        }
    }

    private async Task FanInAsync()
    {
        using var owner = await host.OwnerAsync();
        var channel = await host.ChannelAsync(owner);
        var conversations = Enumerable.Range(0, Conversations).Select(_ => $"load-{IdFactory.System.NewGuid():N}").ToList();
        var refused = new ConcurrentBag<HttpStatusCode>();

        var started = Stopwatch.StartNew();
        await Parallel.ForEachAsync(conversations, new ParallelOptions { MaxDegreeOfParallelism = 64, CancellationToken = TestContext.Current.CancellationToken }, async (conversation, _) =>
        {
            var status = await host.WebhookAsync(channel, host.Platform.Request(conversation, $"Question from {conversation}", addressed: true));
            if (status != HttpStatusCode.OK)
            {
                refused.Add(status);
            }
        });
        var accepted = started.Elapsed;
        var until = TimeProvider.System.GetUtcNow() + _budget;
        var progress = new List<string>();
        while (true)
        {
            var reached = host.Platform.Received.Select(message => message.Conversation).ToHashSet(StringComparer.Ordinal);
            reached.IntersectWith(conversations);
            if (reached.Count == Conversations)
            {
                break;
            }

            if (progress.Count == 0 || started.Elapsed.TotalSeconds >= progress.Count * 30)
            {
                progress.Add($"{started.Elapsed.TotalSeconds:0} s: {reached.Count}");
            }

            TimeProvider.System.GetUtcNow().Should().BeBefore(until, $"every conversation is answered within {_budget.TotalMinutes} minutes ({string.Join("; ", progress)})");
            await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        }

        var answered = started.Elapsed;
        TestContext.Current.SendDiagnosticMessage($"R4 fan-in: {Conversations} conversations accepted in {accepted.TotalSeconds:0.0} s and answered in {answered.TotalSeconds:0} s.");
        refused.Should().BeEmpty("the webhook answers each request at once and queues the work");
        var replies = host.Platform.Received.Where(message => conversations.Contains(message.Conversation)).GroupBy(message => message.Conversation).ToList();
        replies.Should().HaveCount(Conversations);
        replies.Should().OnlyContain(group => group.Count() == 1, "each message is answered once");
    }
}
