using Prism.Agents.Models;
using Prism.Agents.Runs;
using Prism.Gateway;

namespace Prism.Agents.Tests.Models;

/// <summary>WP-1.4: each exception of Prism Gateway ends the run, or does not, as design 05, section 5.1 says, and the gateway's code, retry flag
/// and retry time reach the error unchanged (EXT-6).</summary>
[Trait("Category", "Unit")]
public sealed class ModelErrorMapperTests
{
    private static readonly ModelRef Helper = ModelRef.Parse("scripted/helper");

    public static TheoryData<string, string, RunEndReason?> Rows() => new()
    {
        { "auth", AgentErrorCodes.ModelAuthFailed, RunEndReason.ModelFailed },
        { "throttled", AgentErrorCodes.ModelRateLimited, RunEndReason.ModelFailed },
        { "timeout", AgentErrorCodes.ModelTimeout, RunEndReason.ModelFailed },
        { "unavailable", AgentErrorCodes.ModelUnavailable, RunEndReason.ModelFailed },
        { "request", AgentErrorCodes.ModelBadRequest, RunEndReason.ModelFailed },
        { "response", AgentErrorCodes.ModelBadResponse, RunEndReason.ModelFailed },
        { "capability", AgentErrorCodes.ModelCapabilityMissing, RunEndReason.ModelFailed },
        { "model.unknown", AgentErrorCodes.ModelUnknown, RunEndReason.ModelFailed },
        { "connection.unknown", AgentErrorCodes.ConnectionUnknown, RunEndReason.ModelFailed },
        { "route.unknown", AgentErrorCodes.RouteUnknown, RunEndReason.ModelFailed },
        { "not_permitted", AgentErrorCodes.ModelNotPermitted, RunEndReason.ModelFailed },
        { "quota", AgentErrorCodes.QuotaExhausted, RunEndReason.QuotaExhausted },
        { "endpoint", AgentErrorCodes.EndpointBlocked, RunEndReason.ModelFailed },
        { "gateway", AgentErrorCodes.GatewayUnavailable, null },
        { "configuration", AgentErrorCodes.Unexpected, RunEndReason.ModelFailed },
        { "forbidden", AgentErrorCodes.Unexpected, RunEndReason.ModelFailed },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void Each_exception_ends_the_run_or_does_not_as_its_row_says(string name, string code, RunEndReason? reason)
    {
        var exception = Exception(name);

        var failure = ModelErrorMapper.Map(exception)!;

        failure.Error.Code.Should().Be(code);
        failure.EndReason.Should().Be(reason);
        failure.EndsRun.Should().Be(reason is not null);
        failure.Error.Retryable.Should().Be(exception.Retryable, "the gateway's retry flag reaches the error unchanged");
        failure.Error.RetryAfter.Should().Be(exception.RetryAfter);
        failure.Error.Metadata!["gatewayCode"].Should().Be(exception.Code);
        AgentErrorCatalogue.TryGet(failure.Error.Code, out var descriptor).Should().BeTrue();
        failure.Error.Kind.Should().Be(descriptor!.Kind);
    }

    [Fact]
    public void The_gateways_message_detail_model_and_request_id_reach_the_error()
    {
        var exception = new ModelThrottledException("The provider refused for load.", Helper, TimeSpan.FromSeconds(30), null)
        {
            Detail = "rate_limit_exceeded",
            ProviderRequestId = "req_123",
        };

        var error = ModelErrorMapper.Map(exception)!.Error;

        error.Message.Should().Be("The provider refused for load.");
        error.Metadata.Should().Contain(new KeyValuePair<string, object?>("model", "scripted/helper"))
            .And.Contain(new KeyValuePair<string, object?>("detail", "rate_limit_exceeded"))
            .And.Contain(new KeyValuePair<string, object?>("providerRequestId", "req_123"));
        (error.Retryable, error.RetryAfter).Should().Be((true, TimeSpan.FromSeconds(30)));
        ModelErrorMapper.Map(new GatewayConfigurationException("Prism:Gateway:X is wrong.", "gateway.configuration"))!.Error.Message
            .Should().Be(AgentErrorCatalogue.Get(AgentErrorCodes.Unexpected).DefaultMessage, "an unforeseen error says nothing of its cause");
    }

    [Fact]
    public void A_used_up_quota_carries_what_the_gateway_said()
    {
        var resets = new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero);
        var exception = new QuotaExceededException(QuotaKind.TokensPerDay, 1_000_000, 1_000_250, resets, TimeSpan.FromHours(3));

        var failure = ModelErrorMapper.Map(exception)!;

        failure.Error.Metadata.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["gatewayCode"] = "quota.exceeded",
            ["quota"] = "TokensPerDay",
            ["limit"] = 1_000_000m,
            ["used"] = 1_000_250m,
            ["resetsAt"] = resets,
        });
        failure.Error.RetryAfter.Should().Be(TimeSpan.FromHours(3));
    }

    [Fact]
    public void When_the_active_time_had_ended_the_run_ends_on_its_time_limit_whatever_the_call_ended_with()
    {
        foreach (var exception in new Exception[] { Exception("unavailable"), Exception("auth"), new OperationCanceledException() })
        {
            var failure = ModelErrorMapper.Map(exception, activeTimeEnded: true)!;
            (failure.Error.Code, failure.EndReason).Should().Be((AgentErrorCodes.RunTimeLimit, RunEndReason.TimeLimit));
        }

        ModelErrorMapper.Map(new OperationCanceledException()).Should().BeNull("a cancellation within the time is the stepper's");
        ModelErrorMapper.Map(new InvalidOperationException()).Should().BeNull();
        ModelErrorMapper.Map(new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ToolFailed))).Should().BeNull();
        ModelErrorMapper.Map(new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.LimitsCostUnpriced)))!.EndReason.Should().Be(RunEndReason.CostBudget);
    }

    private static ModelException Exception(string name) => name switch
    {
        "auth" => new ModelAuthenticationException("401", Helper, null),
        "throttled" => new ModelThrottledException("429", Helper, TimeSpan.FromSeconds(12), null),
        "timeout" => new ModelTimeoutException("timeout", Helper, null),
        "unavailable" => new ModelUnavailableException("503", Helper, null, null),
        "request" => new ModelRequestException("400", Helper, null),
        "response" => new ModelResponseException("cut off", Helper, null),
        "capability" => new ModelCapabilityException(Helper, ModelCapabilities.Tools, null),
        "model.unknown" or "connection.unknown" or "route.unknown" => new ModelUnknownException(name, "unknown", Helper),
        "not_permitted" => new ModelNotPermittedException("not for this tenant", Helper),
        "quota" => new QuotaExceededException(QuotaKind.CostPerMonth, 100, 100, DateTimeOffset.UnixEpoch, TimeSpan.FromDays(1)),
        "endpoint" => new EndpointBlockedException("tenant-ollama", "a private address"),
        "gateway" => new GatewayUnavailableException("The quota store could not be reached.", new TimeoutException()),
        "configuration" => new GatewayConfigurationException(["Prism:Gateway:Retry:MaxAttempts is 0."]),
        "forbidden" => new GatewayForbiddenException("gateway.settings.write"),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };
}
