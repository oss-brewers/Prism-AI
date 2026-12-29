namespace Prism.Studio.Planes.Http.Tests;

/// <summary>T12.3, L06, section 4: each component's refusal, in its own form, becomes Studio's error with the component's code kept.</summary>
public sealed class ComponentProblemsTests
{
    [Fact]
    public void A_problem_of_Prism_Agents_keeps_its_code_and_retryable_flag()
    {
        var error = ComponentProblems.Translate(Components.Agents, 429, """{"code":"run.limit_exceeded","detail":"Too many runs.","retryable":true}""", null).Error;
        error.Code.Should().Be("run.limit_exceeded");
        error.Kind.Should().Be(ErrorKind.Limit);
        error.Retryable.Should().BeTrue();
        error.Message.Should().Be("Too many runs.");
        error.Details["component"].Should().Be(Components.Agents);
    }

    [Fact]
    public void An_error_of_Prism_Gateway_is_read_from_its_error_object()
    {
        var error = ComponentProblems.Translate(Components.Gateway, 400, """{"error":{"message":"Bad model.","type":"model_error","code":"model.bad_request","retryable":false}}""", null).Error;
        error.Code.Should().Be("model.bad_request");
        error.Kind.Should().Be(ErrorKind.Validation);
        error.Message.Should().Be("Bad model.");
    }

    [Fact]
    public void A_problem_of_Prism_AI_Workflow_has_its_title_made_its_code()
    {
        var error = ComponentProblems.Translate(Components.Workflow, 409, """{"title":"Instance already terminal","status":409}""", null).Error;
        error.Code.Should().Be("workflow.instance_already_terminal");
        error.Kind.Should().Be(ErrorKind.Conflict);
    }

    [Fact]
    public void Field_errors_are_kept()
    {
        var error = ComponentProblems.Translate(Components.Workflow, 400, """{"title":"One or more validation errors occurred.","errors":{"topic":["The topic is required."]}}""", null).Error;
        error.Code.Should().Be("studio.validation");
        error.Fields.Should().ContainSingle().Which.Field.Should().Be("topic");
    }

    [Theory]
    [InlineData(403, """{"code":"auth.forbidden","detail":"Missing runs.start."}""")]
    [InlineData(403, """{"error":{"code":"gateway.forbidden","message":"no"}}""")]
    [InlineData(403, "")]
    [InlineData(401, "")]
    public void A_refusal_of_the_components_authoriser_names_the_permission(int status, string body)
    {
        var error = ComponentProblems.Translate(Components.Agents, status, body, "runs.start").Error;
        error.Code.Should().Be(StudioErrors.AuthComponentRefused);
        error.Details["permission"].Should().Be("runs.start");
    }

    [Fact]
    public void A_refusal_with_a_code_of_its_own_keeps_it()
    {
        var error = ComponentProblems.Translate(Components.Agents, 403, """{"code":"approval.decision_refused","detail":"Not an assignee."}""", "approvals.decide").Error;
        error.Code.Should().Be("approval.decision_refused");
        error.Kind.Should().Be(ErrorKind.Forbidden);
    }

    [Theory]
    [InlineData(412, """{"code":"settings.version_conflict"}""")]
    [InlineData(428, """{"error":{"code":"settings.version_conflict"}}""")]
    public void A_stale_version_is_a_conflict(int status, string body) =>
        ComponentProblems.Translate(Components.Gateway, status, body, null).Should().BeOfType<PlaneConflictException>()
            .Which.Error.Code.Should().Be(StudioErrors.PlaneVersionConflict);

    [Fact]
    public void Settings_beyond_the_deployment_are_Studios_policy_error() =>
        ComponentProblems.Translate(Components.Gateway, 400, """{"error":{"code":"settings.exceeds_deployment","message":"Too high."}}""", null).Error.Code
            .Should().Be(StudioErrors.PolicyExceedsDeployment);

    [Theory]
    [InlineData("")]
    [InlineData("""{"code":"run.not_found"}""")]
    [InlineData("""{"code":"agent.unknown"}""")]
    [InlineData("not json")]
    public void Not_found_is_Studios_not_found(string body) =>
        ComponentProblems.Translate(Components.Agents, 404, body, null).Error.Code.Should().Be(StudioErrors.NotFound);

    [Fact]
    public void Not_offered_is_unsupported() =>
        ComponentProblems.Translate(Components.Agents, 501, """{"code":"host.not_supported","detail":"No queue."}""", null).Error.Code.Should().Be(StudioErrors.PlaneUnsupported);

    [Theory]
    [InlineData(409, "agents.conflict")]
    [InlineData(429, "agents.limit")]
    [InlineData(422, "agents.refused")]
    public void A_refusal_without_a_code_has_one_of_the_component(int status, string code) =>
        ComponentProblems.Translate(Components.Agents, status, null, null).Error.Code.Should().Be(code);

    [Fact]
    public void A_title_becomes_a_slug() => ComponentProblems.Slug(" Invalid state -- for this action! ").Should().Be("invalid_state_for_this_action");
}
