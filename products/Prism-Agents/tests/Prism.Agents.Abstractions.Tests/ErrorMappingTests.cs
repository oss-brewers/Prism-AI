namespace Prism.Agents.Abstractions.Tests;

/// <summary>WP-0.3: what an adapter throws becomes an <see cref="AgentError"/> (design 01, section 8).</summary>
[Trait("Category", "Unit")]
public sealed class ErrorMappingTests
{
    public static TheoryData<Exception, string, ErrorKind, bool> ModelPort => new()
    {
        { new TransientPortException("connection reset"), "model.unavailable", ErrorKind.DependencyFailed, true },
        { new ThrottledPortException("429", TimeSpan.FromSeconds(7)), "model.rate_limited", ErrorKind.RateLimited, true },
        { new TimeoutPortException("no answer in 30 s"), "model.timeout", ErrorKind.DependencyFailed, true },
        { new PermanentPortException("400: unknown parameter"), "model.bad_request", ErrorKind.Unprocessable, false },
        { new AuthenticationPortException("401"), "model.auth_failed", ErrorKind.DependencyFailed, false },
        { new CapabilityNotSupportedException("structured-output"), "model.capability_missing", ErrorKind.Unprocessable, false },
    };

    public static TheoryData<Exception, string, bool> StorePort => new()
    {
        { new TransientPortException("connection reset"), "store.unavailable", true },
        { new ThrottledPortException("too many connections"), "store.unavailable", true },
        { new TimeoutPortException("statement timeout"), "store.unavailable", true },
        { new PermanentPortException("constraint"), "store.unavailable", false },
        { new AuthenticationPortException("password authentication failed"), "store.unavailable", false },
        { new CapabilityNotSupportedException("listen"), "store.unavailable", false },
    };

    [Theory]
    [MemberData(nameof(ModelPort))]
    public void Each_port_exception_maps_to_the_code_and_retry_flag_of_design_01(Exception exception, string code, ErrorKind kind, bool retryable)
    {
        var error = PortErrorMapper.Map(exception, PortErrorCodes.Model);
        error.Code.Should().Be(code);
        error.Kind.Should().Be(kind);
        error.Retryable.Should().Be(retryable).And.Be(((PortException)exception).Retryable);
        error.Message.Should().Be(exception.Message);
    }

    [Theory]
    [MemberData(nameof(StorePort))]
    public void A_port_with_one_code_maps_every_failure_to_it_and_keeps_the_retry_flag(Exception exception, string code, bool retryable)
    {
        var error = PortErrorMapper.Map(exception, PortErrorCodes.Store);
        error.Code.Should().Be(code);
        error.Retryable.Should().Be(retryable);
    }

    [Fact]
    public void A_throttle_keeps_its_delay_and_a_missing_capability_names_it()
    {
        PortErrorMapper.Map(new ThrottledPortException("busy", TimeSpan.FromSeconds(7)), PortErrorCodes.Model).RetryAfter.Should().Be(TimeSpan.FromSeconds(7));
        var sandbox = PortErrorMapper.Map(new CapabilityNotSupportedException("network-allow-list"), PortErrorCodes.Sandbox);
        sandbox.Code.Should().Be("sandbox.control_unavailable");
        sandbox.Metadata.Should().ContainKey("capability").WhoseValue.Should().Be("network-allow-list");
        new CapabilityNotSupportedException("files").Message.Should().Be("The adapter does not support 'files'.");
    }

    [Fact]
    public void The_presets_of_each_port_use_catalogued_codes()
    {
        foreach (var codes in new[] { PortErrorCodes.Model, PortErrorCodes.Store, PortErrorCodes.Sandbox, PortErrorCodes.Knowledge, PortErrorCodes.Tool })
        {
            foreach (var code in new[] { codes.Unavailable, codes.RateLimited, codes.Timeout, codes.Rejected, codes.AuthenticationFailed, codes.CapabilityMissing }.OfType<string>())
            {
                AgentErrorCatalogue.TryGet(code, out _).Should().BeTrue(code);
            }
        }

        PortErrorMapper.Map(new TransientPortException("down"), PortErrorCodes.Knowledge).Code.Should().Be("knowledge.unavailable");
        PortErrorMapper.Map(new PermanentPortException("bad input"), PortErrorCodes.Tool).Code.Should().Be("tool.failed");
    }

    [Fact]
    public void An_unknown_exception_maps_to_unexpected_and_keeps_no_inner_message()
    {
        var secret = new InvalidOperationException("Host=db;Password=hunter2");
        var error = PortErrorMapper.Map(secret, PortErrorCodes.Store);
        error.Code.Should().Be("unexpected");
        error.Kind.Should().Be(ErrorKind.Unexpected);
        error.Retryable.Should().BeFalse();
        error.Message.Should().NotContain("hunter2").And.Be("An unexpected error occurred. Its cause is in the log of the host.");
    }

    [Fact]
    public void An_agent_exception_keeps_its_error_and_a_cancellation_is_a_cancellation()
    {
        var refused = new RunRefusedException(AgentErrorCatalogue.Create(AgentErrorCodes.QuotaExceeded));
        PortErrorMapper.Map(refused, PortErrorCodes.Store).Should().BeSameAs(refused.Error);
        PortErrorMapper.Map(new OperationCanceledException(), PortErrorCodes.Model).Code.Should().Be("run.cancelled");
    }

    [Fact]
    public void Mapping_refuses_nulls()
    {
        var noException = () => PortErrorMapper.Map(null!, PortErrorCodes.Model);
        var noCodes = () => PortErrorMapper.Map(new TransientPortException("x"), null!);
        noException.Should().Throw<ArgumentNullException>();
        noCodes.Should().Throw<ArgumentNullException>();
        var noCapability = () => new CapabilityNotSupportedException(null!);
        noCapability.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Port_exceptions_keep_the_underlying_exception_for_the_log()
    {
        var inner = new IOException("socket");
        new TransientPortException("down", inner).InnerException.Should().BeSameAs(inner);
        new ThrottledPortException("busy", null, inner).InnerException.Should().BeSameAs(inner);
        new TimeoutPortException("slow", inner).InnerException.Should().BeSameAs(inner);
        new PermanentPortException("no", inner).InnerException.Should().BeSameAs(inner);
        new AuthenticationPortException("401", inner).InnerException.Should().BeSameAs(inner);
    }
}
