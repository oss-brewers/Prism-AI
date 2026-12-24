using System.Text.Json;
using AwesomeAssertions;
using Prism.Agents.Storage;
using Xunit;

namespace Prism.Agents.Conformance.Stores;

/// <summary><c>TCK-STORE</c> for <see cref="IContextItemStore"/> (design 03, section 6; design 07, section 4): an item is read back whole, the
/// first item of a key is kept, items come back in order of step and key, another tenant reads and writes none, an item needs its run, and a
/// run's items go with the run and with its session.</summary>
/// <typeparam name="TFixture">The adapter's fixture.</typeparam>
/// <param name="fixture">The fixture.</param>
[Trait("Category", "Conformance")]
public abstract class ContextItemStoreConformanceTests<TFixture>(TFixture fixture) : StoreConformanceTests<TFixture>(fixture)
    where TFixture : IStoreFixture
{
    /// <summary>An item is recorded and read back whole.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task An_item_is_recorded_and_read_back_whole()
    {
        var (stores, items) = await ItemsAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        var at = Next();
        await items.RecordAsync(Tenants.First, run.Id, [Item(0, "notes", "the policy says 30 days", at, sources: """[{"dataset":"policies","chunk":"c1"}]""", tokens: 7)], Ct);

        var read = (await items.ReadAsync(Tenants.First, run.Id, Ct)).Should().ContainSingle().Subject;
        (read.Tenant, read.Run, read.Step, read.ProviderKey, read.Cadence, read.Tokens, read.CreatedAt).Should().Be((Tenants.First, run.Id, 0, "notes", ContextCadence.Run, 7, at));
        read.Content.GetProperty("text").GetString().Should().Be("the policy says 30 days");
        read.Sources!.Value[0].GetProperty("chunk").GetString().Should().Be("c1");
        read.ContentSha256.Should().HaveLength(64);
    }

    /// <summary>The first item of a step and key is kept: a second write of it changes nothing.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task The_first_item_of_a_key_is_kept()
    {
        var (stores, items) = await ItemsAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        await items.RecordAsync(Tenants.First, run.Id, [Item(0, "notes", "first", Next())], Ct);
        await items.RecordAsync(Tenants.First, run.Id, [Item(0, "notes", "second", Next())], Ct);

        (await items.ReadAsync(Tenants.First, run.Id, Ct)).Should().ContainSingle().Which.Content.GetProperty("text").GetString().Should().Be("first");
    }

    /// <summary>Items come back in order of step, then of key.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Items_come_back_in_order_of_step_and_key()
    {
        var (stores, items) = await ItemsAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        await items.RecordAsync(Tenants.First, run.Id, [Item(1, "b", "1b", Next(), ContextCadence.Step), Item(0, "b", "0b", Next())], Ct);
        await items.RecordAsync(Tenants.First, run.Id, [Item(1, "a", "1a", Next(), ContextCadence.Step), Item(0, "a", "0a", Next())], Ct);

        (await items.ReadAsync(Tenants.First, run.Id, Ct)).Select(i => (i.Step, i.ProviderKey)).Should().Equal((0, "a"), (0, "b"), (1, "a"), (1, "b"));
    }

    /// <summary>Another tenant reads no item of the run, and cannot record one for it.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Another_tenant_reads_and_writes_no_item_of_the_run()
    {
        var (stores, items) = await ItemsAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        await items.RecordAsync(Tenants.First, run.Id, [Item(0, "notes", "secret", Next())], Ct);

        (await items.ReadAsync(Tenants.Second, run.Id, Ct)).Should().BeEmpty();
        var write = async () => await items.RecordAsync(Tenants.Second, run.Id, [Item(1, "notes", "theirs", Next())], Ct);
        await write.Should().ThrowAsync<InvalidOperationException>();
        (await items.ReadAsync(Tenants.First, run.Id, Ct)).Should().ContainSingle();
    }

    /// <summary>An item needs its run.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task An_item_of_a_run_that_does_not_exist_is_refused()
    {
        var (_, items) = await ItemsAsync();
        var write = async () => await items.RecordAsync(Tenants.First, new RunId(Guid.NewGuid().ToString("N")), [Item(0, "notes", "lost", Next())], Ct);
        await write.Should().ThrowAsync<InvalidOperationException>();
    }

    /// <summary>A run's items go with the run, and with its session.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_runs_items_go_with_the_run_and_with_its_session()
    {
        var (stores, items) = await ItemsAsync();
        var first = await CreatedAsync(stores, Tenants.First);
        var second = await CreatedAsync(stores, Tenants.First);
        await items.RecordAsync(Tenants.First, first.Id, [Item(0, "notes", "one", Next())], Ct);
        await items.RecordAsync(Tenants.First, second.Id, [Item(0, "notes", "two", Next())], Ct);

        await stores.Runs.DeleteAsync(Tenants.First, first.Id, Ct);
        await stores.Sessions.DeleteAsync(Tenants.First, second.Session, Ct);

        (await items.ReadAsync(Tenants.First, first.Id, Ct)).Should().BeEmpty();
        (await items.ReadAsync(Tenants.First, second.Id, Ct)).Should().BeEmpty();
    }

    private async Task<(StoreSet Stores, IContextItemStore Items)> ItemsAsync()
    {
        var stores = await StoresAsync();
        var items = stores.ContextItems ?? throw new InvalidOperationException("The adapter's StoreSet has no ContextItems: give the store set its context item store.");
        return (stores, items);
    }

    private static NewContextItem Item(int step, string key, string text, DateTimeOffset at, ContextCadence cadence = ContextCadence.Run, string? sources = null, int? tokens = null) => new()
    {
        Step = step,
        ProviderKey = key,
        Cadence = cadence,
        Content = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["key"] = key, ["text"] = text }),
        Sources = sources is null ? null : JsonElement.Parse(sources),
        Tokens = tokens,
        CreatedAt = at,
    };
}
