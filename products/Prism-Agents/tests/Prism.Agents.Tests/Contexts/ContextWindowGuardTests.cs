using Microsoft.Extensions.AI;
using Prism.Agents.Contexts;
using Prism.Gateway;

namespace Prism.Agents.Tests.Contexts;

/// <summary>WP-5.2: the window guard, the last line before a model call (design 07, section 3; GWY-10): a request over the usable window is refused
/// before the call, and with an estimated count the guard keeps a margin.</summary>
[Trait("Category", "Unit")]
public sealed class ContextWindowGuardTests
{
    private static readonly IReadOnlyList<ChatMessage> Request = [new(ChatRole.User, "hello")];

    [Theory]
    [InlineData(900, false)]
    [InlineData(1_000, false)]
    [InlineData(1_001, true)]
    public void A_request_over_the_usable_window_is_refused_before_the_call(int estimate, bool refused)
    {
        var windows = new[] { Window(window: 1_200, output: 200, estimate, approximate: false) };

        var check = () => ContextWindowGuard.Check(windows, Request, null);

        if (refused)
        {
            var error = check.Should().Throw<AgentException>().Which.Error;
            (error.Code, error.Metadata!["usable"], error.Metadata["margin"]).Should().Be((AgentErrorCodes.ContextWindowExceeded, 1_000, 0));
        }
        else
        {
            check.Should().NotThrow();
        }
    }

    [Theory]
    [InlineData(900, false)]
    [InlineData(901, true)]
    [InlineData(1_000, true)]
    public void The_margin_widens_with_an_estimated_counter(int estimate, bool refused)
    {
        var windows = new[] { Window(window: 1_200, output: 200, estimate, approximate: true) };

        var check = () => ContextWindowGuard.Check(windows, Request, null);

        if (refused)
        {
            var error = check.Should().Throw<AgentException>().Which.Error;
            (error.Metadata!["margin"], error.Metadata["approximate"]).Should().Be((100, true));
            error.Message.Should().Contain("estimate");
        }
        else
        {
            check.Should().NotThrow();
        }
    }

    [Fact]
    public void Every_model_of_the_route_must_have_room()
    {
        var windows = new[] { Window(window: 10_000, output: 0, 2_000, approximate: false, name: "large"), Window(window: 1_500, output: 0, 2_000, approximate: false, name: "small") };

        var check = () => ContextWindowGuard.Check(windows, Request, null);

        check.Should().Throw<AgentException>().Which.Error.Metadata!["model"].Should().Be("scripted/small");
    }

    [Fact]
    public void The_maximum_output_of_the_call_is_kept_from_the_window()
    {
        var model = new ModelDescriptor(ModelRef.Parse("scripted/m"), ModelKind.Chat, ModelCapabilities.None, 1_000, 300, null, null);
        var catalogue = Substitute.For<IModelCatalogue>();
        var counter = Counter(10, approximate: false);
        catalogue.GetTokenCounter(model).Returns(counter);

        var windows = ContextWindowGuard.WindowsOf(catalogue, [model], new ChatOptions { MaxOutputTokens = 500 });

        windows.Should().ContainSingle().Which.Usable.Should().Be(500, "the call's own maximum output is kept, before the model's");
        ContextWindowGuard.WindowsOf(catalogue, [model], null).Single().Usable.Should().Be(700);
        ContextWindowGuard.WindowsOf(null, [model], null).Should().BeEmpty("with no catalogue there is no window to check against");
    }

    private static ModelWindow Window(int window, int output, int estimate, bool approximate, string name = "m") =>
        new(new ModelDescriptor(ModelRef.Parse($"scripted/{name}"), ModelKind.Chat, ModelCapabilities.None, window, output, null, null), window, output, Counter(estimate, approximate));

    private static ITokenCounter Counter(int estimate, bool approximate)
    {
        var counter = Substitute.For<ITokenCounter>();
        counter.IsApproximate.Returns(approximate);
        counter.Count(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatOptions?>()).Returns(estimate);
        return counter;
    }
}
