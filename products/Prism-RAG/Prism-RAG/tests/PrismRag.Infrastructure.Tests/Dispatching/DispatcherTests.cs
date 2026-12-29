using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel;

namespace PrismRag.Infrastructure.Tests.Dispatching;

public sealed record CreateThing(string Name) : ICommand<int>;

public sealed record FindThing(string Name) : IQuery<string>;

public sealed record Orphan : ICommand<int>;

public sealed record Twice : IQuery<int>;

/// <summary>What the handlers and behaviours of a test saw, in order.</summary>
public sealed class Journal
{
    public IList<string> Steps { get; } = [];

    public Func<Result<int>> CommandOutcome { get; set; } = () => 42;
}

public sealed class CreateThingHandler(Journal journal, FakeUnit unit) : ICommandHandler<CreateThing, int>
{
    public Task<Result<int>> HandleAsync(CreateThing command, CancellationToken cancellationToken)
    {
        journal.Steps.Add("handler");
        unit.HasChanges = true;
        return Task.FromResult(journal.CommandOutcome());
    }
}

public sealed class FindThingHandler(Journal journal, FakeUnit unit) : IQueryHandler<FindThing, string>
{
    public Task<Result<string>> HandleAsync(FindThing query, CancellationToken cancellationToken)
    {
        journal.Steps.Add("handler");
        unit.HasChanges = true;
        return Task.FromResult<Result<string>>("found " + query.Name);
    }
}

public sealed class TwiceFirst : IQueryHandler<Twice, int>
{
    public Task<Result<int>> HandleAsync(Twice query, CancellationToken cancellationToken) => Task.FromResult<Result<int>>(1);
}

public sealed class TwiceSecond : IQueryHandler<Twice, int>
{
    public Task<Result<int>> HandleAsync(Twice query, CancellationToken cancellationToken) => Task.FromResult<Result<int>>(2);
}

public sealed class NameRequired(Journal journal) : IRequestValidator<CreateThing>
{
    public IEnumerable<KeyValuePair<string, string>> Validate(CreateThing request)
    {
        journal.Steps.Add("validate");
        if (string.IsNullOrEmpty(request.Name))
        {
            yield return new("name", "A name is required.");
        }
    }
}

public sealed class NameShort(Journal journal) : IRequestValidator<CreateThing>
{
    public IEnumerable<KeyValuePair<string, string>> Validate(CreateThing request)
    {
        journal.Steps.Add("validate");
        if (request.Name.Length is 0 or > 5)
        {
            yield return new("name", "A name has one to five characters.");
        }
    }
}

public sealed class NoForbidden(Journal journal) : IRequestAuthorizer<CreateThing>
{
    public Task<Result> AuthorizeAsync(CreateThing request, CancellationToken cancellationToken)
    {
        journal.Steps.Add("authorize");
        return Task.FromResult(request.Name == "nope" ? Result.Failure(Error.Forbidden("thing.forbidden", "Not this one.")) : Result.Success());
    }
}

/// <summary>A unit of work that records what the behaviour asked of it.</summary>
public class FakeUnit : IUnitOfWork
{
    public bool HasChanges { get; set; }

    public int Saves { get; private set; }

    public int Discards { get; private set; }

    public Result SaveOutcome { get; set; } = Result.Success();

    public Task<Result> SaveChangesAsync(CancellationToken cancellationToken)
    {
        Saves++;
        HasChanges = false;
        return Task.FromResult(SaveOutcome);
    }

    public void DiscardChanges()
    {
        Discards++;
        HasChanges = false;
    }
}

public sealed class OtherUnit : FakeUnit;

[Trait("Category", "Unit")]
public sealed class DispatcherTests : IDisposable
{
    private readonly ServiceProvider _root;
    private readonly AsyncServiceScope _scope;

    public DispatcherTests()
    {
        var services = new ServiceCollection();
        services.AddPrismRagDispatching();
        services.AddRequestHandlersFrom(typeof(DispatcherTests).Assembly);
        services.AddScoped<Journal>();
        services.AddScoped<FakeUnit>();
        services.AddScoped<OtherUnit>();
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<FakeUnit>());
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<OtherUnit>());
        _root = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        _scope = _root.CreateAsyncScope();
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private IDispatcher Dispatcher => _scope.ServiceProvider.GetRequiredService<IDispatcher>();

    private Journal Journal => _scope.ServiceProvider.GetRequiredService<Journal>();

    private FakeUnit Unit => _scope.ServiceProvider.GetRequiredService<FakeUnit>();

    [Fact]
    public async Task Send__valid_command__runs_the_steps_in_order_and_saves_once()
    {
        var result = await Dispatcher.SendAsync(new CreateThing("box"), Cancellation);

        result.Value.Should().Be(42);
        Journal.Steps.Should().Equal("validate", "validate", "authorize", "handler");
        Unit.Saves.Should().Be(1);
    }

    [Fact]
    public async Task Send__invalid_command__returns_every_failure_together_and_never_reaches_the_handler()
    {
        var result = await Dispatcher.SendAsync(new CreateThing(string.Empty), Cancellation);

        var error = result.Error.Should().BeOfType<ValidationError>().Subject;
        error.Errors["name"].Should().Equal("A name is required.", "A name has one to five characters.");
        Journal.Steps.Should().NotContain("authorize").And.NotContain("handler");
        Unit.Saves.Should().Be(0);
    }

    [Fact]
    public async Task Send__refused_command__returns_the_refusal_and_never_reaches_the_handler()
    {
        var result = await Dispatcher.SendAsync(new CreateThing("nope"), Cancellation);

        result.Error.Kind.Should().Be(ErrorKind.Forbidden);
        Journal.Steps.Should().NotContain("handler");
    }

    [Fact]
    public async Task Send__handler_fails__discards_the_changes_and_saves_nothing()
    {
        Journal.CommandOutcome = () => Error.Conflict("thing.exists", "It exists.");

        var result = await Dispatcher.SendAsync(new CreateThing("box"), Cancellation);

        result.Error.Code.Should().Be("thing.exists");
        Unit.Saves.Should().Be(0);
        Unit.Discards.Should().Be(1);
    }

    [Fact]
    public async Task Send__save_fails__returns_the_save_error()
    {
        Unit.SaveOutcome = Error.PreconditionFailed(PersistenceErrors.StaleCode, "Stale.");

        var result = await Dispatcher.SendAsync(new CreateThing("box"), Cancellation);

        result.Error.Code.Should().Be(PersistenceErrors.StaleCode);
    }

    [Fact]
    public async Task Send__changes_in_two_modules__is_refused_and_discards_both()
    {
        _scope.ServiceProvider.GetRequiredService<OtherUnit>().HasChanges = true;

        var act = () => Dispatcher.SendAsync(new CreateThing("box"), Cancellation);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*changed the data of 2 modules*integration event*");
        Unit.Saves.Should().Be(0);
        Unit.Discards.Should().Be(1);
        _scope.ServiceProvider.GetRequiredService<OtherUnit>().Discards.Should().Be(1);
    }

    [Fact]
    public async Task Query__never_saves_even_when_something_changed()
    {
        var result = await Dispatcher.QueryAsync(new FindThing("box"), Cancellation);

        result.Value.Should().Be("found box");
        Unit.Saves.Should().Be(0);
    }

    [Fact]
    public async Task Send__no_handler__throws_naming_the_request()
    {
        var act = () => Dispatcher.SendAsync(new Orphan(), Cancellation);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage($"No handler is registered for {typeof(Orphan).FullName}. Register a ICommandHandler for it.");
    }

    [Fact]
    public async Task Query__two_handlers__throws()
    {
        var act = () => Dispatcher.QueryAsync(new Twice(), Cancellation);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("2 handlers are registered for *; a request has exactly one.");
    }

    [Fact]
    public async Task Send__traced__the_outermost_step_records_every_request_and_its_error()
    {
        var activities = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Prism.Rag.Dispatching",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activities.Add,
        };
        ActivitySource.AddActivityListener(listener);

        await Dispatcher.SendAsync(new CreateThing("box"), Cancellation);
        await Dispatcher.SendAsync(new CreateThing("nope"), Cancellation);
        await Dispatcher.SendAsync(new CreateThing(string.Empty), Cancellation);
        await Dispatcher.QueryAsync(new FindThing("box"), Cancellation);

        // The validation failure is recorded, so telemetry runs outside validation.
        activities.Select(activity => activity.OperationName).Should().Equal(nameof(CreateThing), nameof(CreateThing), nameof(CreateThing), nameof(FindThing));
        activities.Select(activity => activity.GetTagItem("prism.rag.request.kind")).Should().Equal("command", "command", "command", "query");
        activities[1].Status.Should().Be(ActivityStatusCode.Error);
        activities[1].GetTagItem("prism.rag.error.code").Should().Be("thing.forbidden");
        activities[2].GetTagItem("prism.rag.error.code").Should().Be(ValidationError.DefaultCode);
    }

    [Fact]
    public void Registration__twice__adds_the_behaviours_once()
    {
        var services = new ServiceCollection();

        services.AddPrismRagDispatching();
        services.AddPrismRagDispatching();

        services.Count(descriptor => descriptor.ServiceType == typeof(IPipelineBehavior<,>)).Should().Be(4);
    }

    public void Dispose()
    {
        _scope.Dispose();
        _root.Dispose();
    }
}
