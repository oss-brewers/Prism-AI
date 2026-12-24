using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Hosting;
using Prism.Agents.Security;
using Prism.Agents.Storage.InMemory;
using Prism.Agents.Tenancy;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-3.6, adding to <c>FailClosedTests</c> (design 09, section 10; SEC-9): an authorizer that throws, or does not decide within the
/// gate's time limit, refuses, whether or not it heeds the cancellation it is given; the caller's own cancellation still cancels; and the
/// authorizer of <c>AuthorizeAllForDevelopment()</c> stops a start outside the development environment.</summary>
public sealed partial class FailClosedTests
{
    [Fact]
    public async Task An_authorizer_that_throws_refuses()
    {
        var time = new FakeTimeProvider();
        var gate = new AuthorizationGate(new Throwing(), new InMemoryStores(time).Audit, time);

        (await gate.IsGrantedAsync(Caller, TenantId.Default, Permissions.RunsRead, null, Ct)).Should().BeFalse();
        var demand = async () => await gate.DemandAsync(Caller, TenantId.Default, Permissions.RunsRead, null, Ct);
        (await demand.Should().ThrowAsync<PermissionDeniedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.AuthForbidden);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_authorizer_that_does_not_decide_in_time_refuses(bool heedsCancellation)
    {
        var time = new FakeTimeProvider();
        var authorizer = new Hanging(heedsCancellation);
        var gate = new AuthorizationGate(authorizer, new InMemoryStores(time).Audit, time) { Timeout = TimeSpan.FromSeconds(5) };

        var decision = gate.IsGrantedAsync(Caller, TenantId.Default, Permissions.RunsCancel, null, Ct).AsTask();
        decision.IsCompleted.Should().BeFalse("the authorizer has not answered");
        time.Advance(TimeSpan.FromSeconds(5));

        (await decision).Should().BeFalse("an authorizer that does not answer in time refuses (design 09, section 10)");
    }

    [Fact]
    public async Task The_callers_cancellation_cancels_the_decision()
    {
        var time = new FakeTimeProvider();
        var gate = new AuthorizationGate(new Hanging(heedsCancellation: true), new InMemoryStores(time).Audit, time);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var decision = gate.IsGrantedAsync(Caller, TenantId.Default, Permissions.RunsRead, null, cancel.Token).AsTask();
        await cancel.CancelAsync();

        var awaited = async () => await decision;
        await awaited.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData("Production", true)]
    [InlineData("Staging", true)]
    [InlineData("Development", false)]
    public void The_authorizer_for_development_stops_a_start_outside_development(string environment, bool refused)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment>(new Environment(environment));
        services.AddPrismAgents().AuthorizeAllForDevelopment();
        using var provider = services.BuildServiceProvider();
        var check = provider.GetServices<IHostedService>().OfType<PrismAgentsStartupCheck>().Single();

        var errors = check.Collect(out _);

        errors.Any(e => e.Setting == nameof(IPermissionAuthorizer)).Should().Be(refused);
        provider.GetRequiredService<IPermissionAuthorizer>().Should().BeOfType<AllowAllForDevelopmentAuthorizer>();
    }

    private static ClaimsPrincipal Caller { get; } = new(new ClaimsIdentity([new Claim("sub", "user:ana")], "test"));

    private sealed class Throwing : IPermissionAuthorizer
    {
        public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
            throw new InvalidOperationException("The directory is down.");
    }

    private sealed class Hanging(bool heedsCancellation) : IPermissionAuthorizer
    {
        public async ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct)
        {
            var never = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            return heedsCancellation ? await never.Task.WaitAsync(ct) : await never.Task;
        }
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
