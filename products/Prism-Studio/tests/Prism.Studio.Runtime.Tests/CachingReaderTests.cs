using Microsoft.Extensions.Time.Testing;
using Prism.Studio.Artefacts;

namespace Prism.Studio.Runtime.Tests;

/// <summary>T1.3, STU-PERF-6: one database read for a version in a process's life.</summary>
public sealed class CachingReaderTests
{
    private static readonly WorkspaceId Acme = new("acme");
    private static readonly ArtefactRef Triage = new(ArtefactKind.Agent, "support--triage", "77fa");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero));

    private static PublishedArtefact Artefact(ArtefactRef reference, int size = 10, DateTimeOffset? expires = null) =>
        new(Acme, reference) { Schema = "prism.studio/agent/1", Content = new byte[size], ContentHash = new string('a', 64), ExpiresAt = expires };

    private sealed class CountingReader : IPublishedArtifactReader
    {
        public int Reads;
        public Func<ArtefactRef, PublishedArtefact?> Answer { get; set; } = r => Artefact(r);
        public TaskCompletionSource? Gate { get; set; }
        public bool Fail { get; set; }

        public async ValueTask<PublishedArtefact?> FindAsync(WorkspaceId workspace, ArtefactRef reference, CancellationToken ct)
        {
            Interlocked.Increment(ref Reads);
            if (Gate is not null)
            {
                await Gate.Task;
            }

            return Fail ? throw new ArtefactStoreUnavailableException("down") : Answer(reference);
        }

        public ValueTask<PublishedArtefact?> FindOnlyVersionAsync(WorkspaceId workspace, string pinnedName, CancellationToken ct)
        {
            Interlocked.Increment(ref Reads);
            return ValueTask.FromResult<PublishedArtefact?>(Artefact(new ArtefactRef(ArtefactKind.Agent, pinnedName, "v")));
        }

        public ValueTask<Stream?> OpenBlobAsync(WorkspaceId workspace, string hash, CancellationToken ct) => ValueTask.FromResult<Stream?>(new MemoryStream([1, 2]));
    }

    [Fact]
    public async Task A_version_is_read_once()
    {
        var inner = new CountingReader();
        var reader = new CachingArtifactReader(inner, _time);
        for (var i = 0; i < 5; i++)
        {
            (await reader.FindAsync(Acme, Triage, TestContext.Current.CancellationToken)).Should().NotBeNull();
        }

        _time.Advance(TimeSpan.FromDays(30));
        await reader.FindAsync(Acme, Triage, TestContext.Current.CancellationToken);
        inner.Reads.Should().Be(1, "a published artefact never changes");
    }

    [Fact]
    public async Task Concurrent_misses_make_one_read()
    {
        var inner = new CountingReader { Gate = new TaskCompletionSource() };
        var reader = new CachingArtifactReader(inner, _time);
        var callers = Enumerable.Range(0, 20).Select(_ => reader.FindAsync(Acme, Triage, TestContext.Current.CancellationToken).AsTask()).ToList();
        inner.Gate.SetResult();
        (await Task.WhenAll(callers)).Should().OnlyContain(a => a != null);
        inner.Reads.Should().Be(1);
    }

    [Fact]
    public async Task A_not_found_is_asked_again_after_five_seconds()
    {
        var inner = new CountingReader { Answer = _ => null };
        var reader = new CachingArtifactReader(inner, _time);
        (await reader.FindAsync(Acme, Triage, TestContext.Current.CancellationToken)).Should().BeNull();
        (await reader.FindAsync(Acme, Triage, TestContext.Current.CancellationToken)).Should().BeNull();
        inner.Reads.Should().Be(1);
        inner.Answer = r => Artefact(r);
        _time.Advance(TimeSpan.FromSeconds(5));
        (await reader.FindAsync(Acme, Triage, TestContext.Current.CancellationToken)).Should().NotBeNull("a version published a moment ago is found");
        inner.Reads.Should().Be(2);
    }

    [Fact]
    public async Task A_test_artefact_leaves_at_its_expiry()
    {
        var expires = _time.GetUtcNow().AddHours(1);
        var inner = new CountingReader { Answer = r => Artefact(r, expires: expires) };
        var reader = new CachingArtifactReader(inner, _time);
        await reader.FindAsync(Acme, Triage, TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromMinutes(59));
        await reader.FindAsync(Acme, Triage, TestContext.Current.CancellationToken);
        inner.Reads.Should().Be(1);
        _time.Advance(TimeSpan.FromMinutes(2));
        await reader.FindAsync(Acme, Triage, TestContext.Current.CancellationToken);
        inner.Reads.Should().Be(2);
    }

    [Fact]
    public async Task A_failure_is_not_remembered()
    {
        var inner = new CountingReader { Fail = true };
        var reader = new CachingArtifactReader(inner, _time);
        await FluentActions.Awaiting(() => reader.FindAsync(Acme, Triage, TestContext.Current.CancellationToken).AsTask()).Should().ThrowAsync<ArtefactStoreUnavailableException>();
        inner.Fail = false;
        (await reader.FindAsync(Acme, Triage, TestContext.Current.CancellationToken)).Should().NotBeNull();
        inner.Reads.Should().Be(2);
    }

    [Fact]
    public async Task Past_the_byte_bound_the_least_recently_used_leaves_first()
    {
        var inner = new CountingReader { Answer = r => Artefact(r, size: 40) };
        var reader = new CachingArtifactReader(inner, _time, new ArtefactCacheOptions { CacheBytes = 100 });
        var a = Triage with { Version = "a" };
        var b = Triage with { Version = "b" };
        var c = Triage with { Version = "c" };
        await reader.FindAsync(Acme, a, TestContext.Current.CancellationToken);
        await reader.FindAsync(Acme, b, TestContext.Current.CancellationToken);
        await reader.FindAsync(Acme, a, TestContext.Current.CancellationToken);   // a is now the most recent
        await reader.FindAsync(Acme, c, TestContext.Current.CancellationToken);   // 120 bytes: b leaves
        reader.Bytes.Should().Be(80);
        inner.Reads.Should().Be(3);
        await reader.FindAsync(Acme, a, TestContext.Current.CancellationToken);
        inner.Reads.Should().Be(3);
        await reader.FindAsync(Acme, b, TestContext.Current.CancellationToken);
        inner.Reads.Should().Be(4);
    }

    [Fact]
    public async Task An_artefact_larger_than_the_bound_is_returned_and_not_kept()
    {
        var inner = new CountingReader { Answer = r => Artefact(r, size: 500) };
        var reader = new CachingArtifactReader(inner, _time, new ArtefactCacheOptions { CacheBytes = 100 });
        (await reader.FindAsync(Acme, Triage, TestContext.Current.CancellationToken)).Should().NotBeNull();
        reader.Bytes.Should().Be(0);
    }

    [Fact]
    public async Task Workspaces_and_pinned_names_have_entries_of_their_own()
    {
        var inner = new CountingReader();
        var reader = new CachingArtifactReader(inner, _time);
        await reader.FindAsync(Acme, Triage, TestContext.Current.CancellationToken);
        await reader.FindAsync(new WorkspaceId("globex"), Triage, TestContext.Current.CancellationToken);
        await reader.FindOnlyVersionAsync(Acme, "x-pabcdef012345", TestContext.Current.CancellationToken);
        await reader.FindOnlyVersionAsync(Acme, "x-pabcdef012345", TestContext.Current.CancellationToken);
        inner.Reads.Should().Be(3);
        (await reader.OpenBlobAsync(Acme, "h", TestContext.Current.CancellationToken)).Should().NotBeNull();
    }

    [Fact]
    public async Task A_caller_that_gives_up_does_not_cancel_the_others()
    {
        var inner = new CountingReader { Gate = new TaskCompletionSource() };
        var reader = new CachingArtifactReader(inner, _time);
        using var impatient = new CancellationTokenSource();
        var gaveUp = reader.FindAsync(Acme, Triage, impatient.Token).AsTask();
        var waits = reader.FindAsync(Acme, Triage, TestContext.Current.CancellationToken).AsTask();
        await impatient.CancelAsync();
        await FluentActions.Awaiting(() => gaveUp).Should().ThrowAsync<OperationCanceledException>();
        inner.Gate.SetResult();
        (await waits).Should().NotBeNull();
        inner.Reads.Should().Be(1);
    }
}
