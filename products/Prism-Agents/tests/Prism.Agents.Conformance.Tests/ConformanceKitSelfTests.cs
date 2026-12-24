using System.Reflection;
using Prism.Agents.Conformance.Stores;

namespace Prism.Agents.Conformance.Tests;

/// <summary>WP-1.3: each suite of TCK-STORE fails against a store broken on purpose (design 03, section 6, "self-tested"): one that ignores the
/// tenant, one that commits unconditionally, and one that loses order. A kit that passed them would prove nothing.</summary>
[Trait("Category", "Conformance")]
public sealed class ConformanceKitSelfTests
{
    [Fact]
    public async Task The_run_store_suite_catches_a_store_that_ignores_the_tenant()
    {
        var failed = await FailingCasesAsync(new TenantBlindRuns(new BrokenStoreFixture(Breakage.RunStoreIgnoresTenant)));
        failed.Should().Contain([nameof(RunStoreConformanceTests<>.A_read_with_another_tenants_identifier_finds_nothing),
            nameof(RunStoreConformanceTests<>.The_idempotency_key_is_unique_per_tenant)]);
    }

    [Fact]
    public async Task The_journal_suite_catches_a_journal_that_commits_unconditionally()
    {
        var failed = await FailingCasesAsync(new UnconditionalCommits(new BrokenStoreFixture(Breakage.JournalCommitsUnconditionally)));
        failed.Should().Contain([nameof(StepJournalConformanceTests<>.The_step_commit_is_conditional_and_reaches_each_of_its_three_results),
            nameof(StepJournalConformanceTests<>.Two_writers_on_one_step_leave_one_commit)]);
    }

    [Fact]
    public async Task The_session_suite_catches_a_store_that_loses_order()
    {
        var failed = await FailingCasesAsync(new DisorderedSessions(new BrokenStoreFixture(Breakage.SessionStoreLosesOrder)));
        failed.Should().Contain([nameof(SessionStoreConformanceTests<>.The_append_keeps_order_under_contention),
            nameof(SessionStoreConformanceTests<>.Messages_are_returned_in_order_within_a_range)]);
    }

    [Fact]
    public async Task Every_suite_passes_on_the_in_memory_stores_when_run_the_same_way()
    {
        var fixture = new InMemoryStoreFixture();
        object[] suites = [new InMemoryRunStoreConformance(fixture), new InMemoryStepJournalConformance(fixture), new InMemorySessionStoreConformance(fixture),
            new InMemoryTenantStoreConformance(fixture), new InMemoryAuditStoreConformance(fixture), new InMemoryFileStoreConformance(fixture)];
        foreach (var suite in suites)
        {
            (await FailingCasesAsync(suite)).Should().BeEmpty(suite.GetType().Name);
        }
    }

    // Runs every parameterless case of a suite and returns the names of those that failed.
    private static async Task<List<string>> FailingCasesAsync(object suite)
    {
        var failed = new List<string>();
        foreach (var method in suite.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.GetCustomAttribute<FactAttribute>() is not null and not TheoryAttribute && m.GetParameters().Length == 0))
        {
            try
            {
                await (Task)method.Invoke(suite, null)!;
            }
            catch (Exception)
            {
                failed.Add(method.Name);
            }
        }

        return failed;
    }

    // The suites over the broken fixture; not public, so that the test runner does not run them as test classes.
    private sealed class TenantBlindRuns(BrokenStoreFixture fixture) : RunStoreConformanceTests<BrokenStoreFixture>(fixture);

    private sealed class UnconditionalCommits(BrokenStoreFixture fixture) : StepJournalConformanceTests<BrokenStoreFixture>(fixture);

    private sealed class DisorderedSessions(BrokenStoreFixture fixture) : SessionStoreConformanceTests<BrokenStoreFixture>(fixture);
}
