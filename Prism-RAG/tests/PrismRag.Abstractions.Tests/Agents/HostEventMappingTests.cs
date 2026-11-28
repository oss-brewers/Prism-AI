using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Agents;

namespace PrismRag.Abstractions.Tests.Agents;

[Trait("Category", "Unit")]
public sealed class HostEventMappingTests
{
    [Fact]
    public void Framework_events__map_to_their_host_kinds()
    {
        HostEventMapping.Map(new WorkflowStartedEvent()).Kind.Should().Be(HostEventKinds.RunStarted);
        HostEventMapping.Map(new SuperStepStartedEvent(1)).Kind.Should().Be(HostEventKinds.SuperstepStarted);
        HostEventMapping.Map(new SuperStepCompletedEvent(1)).Kind.Should().Be(HostEventKinds.SuperstepCompleted);
        HostEventMapping.Map(new ExecutorInvokedEvent("parse", "message")).Should().Be(new HostEventData(HostEventKinds.ExecutorInvoked, "parse", HostEventMapping.Empty));
        HostEventMapping.Map(new ExecutorCompletedEvent("parse", null)).ExecutorId.Should().Be("parse");
        HostEventMapping.Map(new WorkflowOutputEvent(JsonSerializer.SerializeToElement(new { value = 3 }), "finish")).Payload.GetProperty("value").GetInt32().Should().Be(3);
    }

    [Fact]
    public void A_failure__keeps_its_kind_and_message__and_never_its_stack()
    {
        var exception = Thrown();

        var failed = HostEventMapping.Map(new ExecutorFailedEvent("parse", exception));
        var error = HostEventMapping.Map(new WorkflowErrorEvent(exception));

        failed.Should().BeEquivalentTo(new { Kind = HostEventKinds.ExecutorFailed, ExecutorId = "parse" }, options => options.ExcludingMissingMembers());
        failed.Payload.GetProperty("message").GetString().Should().Be("The file is damaged.");
        failed.Payload.GetProperty("type").GetString().Should().Be(nameof(InvalidDataException));
        error.Kind.Should().Be(HostEventKinds.RunFailed);
        error.Payload.GetRawText().Should().NotContain(nameof(Thrown), "a stack trace is for the logs");
    }

    [Fact]
    public void A_custom_event__keeps_its_type_and_every_public_property()
    {
        var mapped = HostEventMapping.Map(new StepEvent("parse", 4, TimeSpan.FromMilliseconds(15)));

        mapped.Kind.Should().Be(HostEventKinds.Custom);
        mapped.Payload.GetProperty("type").GetString().Should().Be(typeof(StepEvent).FullName);
        var data = mapped.Payload.GetProperty("data");
        data.GetProperty("NodeId").GetString().Should().Be("parse");
        data.GetProperty("Step").GetInt32().Should().Be(4);
        data.GetProperty("Duration").GetString().Should().Be("00:00:00.0150000");
    }

    [Fact]
    public void A_custom_event_that_cannot_be_written_whole__keeps_its_data()
    {
        var mapped = HostEventMapping.Map(new UnwritableEvent());

        mapped.Payload.GetProperty("data").GetString().Should().Be("kept");
    }

    [Fact]
    public void Data__is_written_as_json__or_kept_as_its_text()
    {
        HostEventMapping.Payload(null).GetRawText().Should().Be("{}");
        HostEventMapping.Payload(new { a = 1 }).GetProperty("a").GetInt32().Should().Be(1);
        HostEventMapping.Payload(new PortableValue(JsonSerializer.SerializeToElement(new { b = 2 }))).GetProperty("b").GetInt32().Should().Be(2);
        HostEventMapping.Payload(new PortableValue("text")).GetString().Should().Be("text");
        HostEventMapping.Payload(new Unwritable()).GetString().Should().Be("unwritable");
    }

    private static InvalidDataException Thrown()
    {
        try
        {
            throw new InvalidDataException("The file is damaged.");
        }
        catch (InvalidDataException exception)
        {
            return exception;
        }
    }

    private sealed class StepEvent(string nodeId, int step, TimeSpan duration) : WorkflowEvent(nodeId)
    {
        public string NodeId { get; } = nodeId;

        public int Step { get; } = step;

        public TimeSpan Duration { get; } = duration;
    }

    // A type cannot be written as JSON, so neither can an object that has one.
    private sealed class UnwritableEvent() : WorkflowEvent("kept")
    {
        private readonly Type _kind = typeof(string);

        public Type Kind => _kind;
    }

    private sealed class Unwritable
    {
        private readonly Type _kind = typeof(string);

        public Type Kind => _kind;

        public override string ToString() => "unwritable";
    }
}
