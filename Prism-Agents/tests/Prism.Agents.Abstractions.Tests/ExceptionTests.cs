using Prism.Agents.Tenancy;

namespace Prism.Agents.Abstractions.Tests;

/// <summary>WP-0.3: the exceptions that operations throw each carry an <see cref="AgentError"/> (design 01, sections 7 and 8).</summary>
[Trait("Category", "Unit")]
public sealed class ExceptionTests
{
    [Fact]
    public void A_configuration_exception_lists_every_error_with_its_key_and_fix()
    {
        ConfigurationError[] errors =
        [
            new("limits.invalid", "Prism:Agents:Limits:MaxSteps", "The limit is 0, which is not positive and finite.", "Set it above zero."),
            new("configuration.invalid", "Prism:Agents:Tenancy:DefaultTenant", "The tenant is 'a b'.", "Use letters."),
        ];
        var exception = new AgentConfigurationException(errors);
        exception.Errors.Should().Equal(errors);
        exception.Agent.Should().BeNull();
        exception.Error.Code.Should().Be(AgentErrorCodes.ConfigurationInvalid);
        exception.Error.Kind.Should().Be(ErrorKind.Validation);
        exception.Message.Should().StartWith("The configuration of Prism-Agents is not valid: 2 errors.")
            .And.Contain("- Prism:Agents:Limits:MaxSteps: The limit is 0, which is not positive and finite. Set it above zero.")
            .And.Contain("- Prism:Agents:Tenancy:DefaultTenant: The tenant is 'a b'. Use letters.");
    }

    [Fact]
    public void A_configuration_exception_of_an_agent_names_the_agent()
    {
        var exception = new AgentConfigurationException([new("tool.risk_missing", "tools[0]", "The tool has no risk class.", "Give it one.")], "support");
        exception.Agent.Should().Be("support");
        exception.Message.Should().StartWith("The definition of the agent 'support' is not valid: 1 error.");
    }

    [Fact]
    public void A_configuration_exception_needs_at_least_one_error()
    {
        var none = () => new AgentConfigurationException([]);
        none.Should().Throw<ArgumentException>();
        var nullList = () => new AgentConfigurationException(null!);
        nullList.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void A_permission_denial_is_auth_forbidden_and_names_the_permission()
    {
        var exception = new PermissionDeniedException("runs.start");
        exception.Permission.Should().Be("runs.start");
        exception.Error.Code.Should().Be(AgentErrorCodes.AuthForbidden);
        exception.Error.Metadata.Should().ContainKey("permission").WhoseValue.Should().Be("runs.start");
        new PermissionDeniedException("runs.read", "Nope.").Message.Should().Be("Nope.");
        var act = () => new PermissionDeniedException(null!);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void A_refusal_and_a_failed_run_carry_their_error()
    {
        var inner = new TimeoutException();
        var refused = new RunRefusedException(AgentErrorCatalogue.Create(AgentErrorCodes.TenantUnresolved), inner);
        refused.Error.Code.Should().Be("tenant.unresolved");
        refused.InnerException.Should().BeSameAs(inner);

        var run = new RunId("run-1");
        var failed = new AgentRunFailedException(run, AgentErrorCatalogue.Create(AgentErrorCodes.RunStepLimit));
        failed.Run.Should().Be(run);
        failed.Message.Should().Be("The run reached its step limit.");
        var noError = () => new AgentException(null!);
        noError.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void A_configuration_error_reads_as_key_message_and_fix()
    {
        new ConfigurationError("c", "Prism:Agents:X", "It is 3.", "Set 4.").ToString().Should().Be("Prism:Agents:X: It is 3. Set 4.");
    }
}
