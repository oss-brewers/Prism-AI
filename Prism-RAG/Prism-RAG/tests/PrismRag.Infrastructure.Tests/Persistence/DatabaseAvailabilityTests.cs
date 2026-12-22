using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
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
    public void A_suspicion__wakes_the_monitor__and_takes_nothing_for_lost()
    {
        using var availability = new DatabaseAvailability();
        var lost = availability.Lost;
        var suspected = availability.Suspected;

        availability.ReportSuspected("a connection took longer than its timeout to open");

        suspected.IsCompleted.Should().BeTrue("the monitor asks the database at once");
        availability.Suspected.IsCompleted.Should().BeFalse("a fresh task for the next suspicion");
        availability.IsAvailable.Should().BeTrue("one failure of a busy database is not a lost database (D-R1-63)");
        lost.IsCancellationRequested.Should().BeFalse();
        FluentActions.Invoking(availability.ThrowIfUnavailable).Should().NotThrow();
    }

    [Fact]
    public void A_suspicion__of_a_database_already_lost__changes_nothing()
    {
        using var availability = new DatabaseAvailability();
        availability.ReportUnavailable("did not answer");
        var suspected = availability.Suspected;

        availability.ReportSuspected("again");

        suspected.IsCompleted.Should().BeFalse("the monitor already asks until it answers");
        availability.IsAvailable.Should().BeFalse();
    }

    [Fact]
    public async Task A_request_whose_own_command_did_not_answer__is_answered_503__and_the_other_requests_go_on()
    {
        // D-R1-63: a loaded test database made one request's connection time out, and every request of the host was then
        // answered 503 until the next check; tests that polled every 100 ms failed on it.
        using var availability = new DatabaseAvailability();
        var middleware = new DatabaseAvailabilityMiddleware(availability, NullLogger<DatabaseAvailabilityMiddleware>.Instance);
        var suspected = availability.Suspected;
        using var services = new ServiceCollection().BuildServiceProvider();
        var failing = new DefaultHttpContext { RequestServices = services };
        failing.Request.Path = "/api/v1/datasets";
        var next = new DefaultHttpContext { RequestServices = services };
        next.Request.Path = "/api/v1/datasets";
        var reached = false;

        await middleware.InvokeAsync(failing, _ => throw new NpgsqlException("The operation has timed out", new TimeoutException()));
        await middleware.InvokeAsync(next, _ =>
        {
            reached = true;
            return Task.CompletedTask;
        });

        failing.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        failing.Response.Headers.RetryAfter.ToString().Should().Be("5");
        suspected.IsCompleted.Should().BeTrue("the monitor is woken to ask the database");
        availability.IsAvailable.Should().BeTrue();
        reached.Should().BeTrue("the next request is not refused on one request's failure");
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
