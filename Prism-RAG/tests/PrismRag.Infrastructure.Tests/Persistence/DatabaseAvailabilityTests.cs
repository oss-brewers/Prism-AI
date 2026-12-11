using Npgsql;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Infrastructure.Tests.Persistence;

/// <summary>
/// What a host knows of its database's availability (D-R1-03): found lost, it cancels the waits on it and refuses new
/// work at once; answering again, it starts afresh. Only a database that did not answer counts, not a server's answer.
/// </summary>
[Trait("Category", "Unit")]
public sealed class DatabaseAvailabilityTests
{
    [Fact]
    public void Lost__cancels_the_waits_and_refuses_new_work__until_the_database_answers_again()
    {
        using var availability = new DatabaseAvailability();
        var before = availability.Lost;

        availability.ReportUnavailable("did not answer");
        var refused = FluentActions.Invoking(availability.ThrowIfUnavailable).Should().Throw<DatabaseUnavailableException>().Which;
        availability.ReportAvailable();

        before.IsCancellationRequested.Should().BeTrue();
        refused.IsTransient.Should().BeTrue("whatever copes with an unreachable database copes with it");
        refused.Should().BeAssignableTo<NpgsqlException>();
        availability.IsAvailable.Should().BeTrue();
        availability.Lost.IsCancellationRequested.Should().BeFalse("a fresh token once the database answers");
        FluentActions.Invoking(availability.ThrowIfUnavailable).Should().NotThrow();
    }

    [Fact]
    public void Reports__repeated__change_nothing_more()
    {
        using var availability = new DatabaseAvailability();
        availability.ReportAvailable();
        availability.ReportUnavailable("first");
        var lost = availability.Lost;

        availability.ReportUnavailable("second");

        availability.Lost.Should().Be(lost);
        availability.IsAvailable.Should().BeFalse();
    }

    [Fact]
    public void Unavailability__is_a_database_that_did_not_answer__not_one_that_answered_with_an_error()
    {
        var timedOut = new NpgsqlException("The operation has timed out", new TimeoutException());
        var deadlock = new PostgresException("deadlock detected", "ERROR", "ERROR", PostgresErrorCodes.DeadlockDetected);

        DatabaseAvailability.IsUnavailability(timedOut).Should().BeTrue();
        DatabaseAvailability.IsUnavailability(new InvalidOperationException("wrapped", timedOut)).Should().BeTrue();
        DatabaseAvailability.IsUnavailability(new DatabaseUnavailableException("lost")).Should().BeTrue();
        deadlock.IsTransient.Should().BeTrue();
        DatabaseAvailability.IsUnavailability(deadlock).Should().BeFalse("the server answered");
        DatabaseAvailability.IsUnavailability(new InvalidOperationException("other")).Should().BeFalse();
        DatabaseAvailability.IsUnavailability(null).Should().BeFalse();
    }

    [Theory]
    [InlineData("Host=db;Database=prismrag;Username=app", true)]
    [InlineData("Host=db;Database=prismrag;Username=app;Timeout=30", false)]
    [InlineData("Host=db;Database=prismrag;Username=app;timeout=30", false)]
    public void ConnectTimeout__a_host_waits_seconds__unless_the_connection_string_says(string connectionString, bool added)
    {
        var host = new NpgsqlConnectionStringBuilder(PersistenceServiceCollectionExtensions.WithConnectTimeout(connectionString));

        host.Timeout.Should().Be(added ? PersistenceServiceCollectionExtensions.HostConnectTimeoutSeconds : 30);
        host.Host.Should().Be("db");
    }
}
