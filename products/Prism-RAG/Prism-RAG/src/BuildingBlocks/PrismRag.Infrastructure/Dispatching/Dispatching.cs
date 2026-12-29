using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel;

namespace PrismRag.Infrastructure.Dispatching;

/// <summary>A request the dispatcher hands to exactly one handler.</summary>
/// <typeparam name="TResult">What a successful handling returns.</typeparam>
public interface IRequest<TResult>;

/// <summary>A request that changes state. Its changes are saved as one unit of work when it succeeds, and discarded when it fails.</summary>
public interface ICommand<TResult> : IRequest<TResult>;

/// <summary>A request that only reads.</summary>
public interface IQuery<TResult> : IRequest<TResult>;

/// <summary>Handles one kind of command.</summary>
public interface ICommandHandler<in TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    /// <summary>Handles the command. A failure is returned, not thrown.</summary>
    Task<Result<TResult>> HandleAsync(TCommand command, CancellationToken cancellationToken);
}

/// <summary>Handles one kind of query.</summary>
public interface IQueryHandler<in TQuery, TResult>
    where TQuery : IQuery<TResult>
{
    /// <summary>Handles the query. A failure is returned, not thrown.</summary>
    Task<Result<TResult>> HandleAsync(TQuery query, CancellationToken cancellationToken);
}

/// <summary>Checks a request before it is handled. Every validator of a request runs; their failures are reported together.</summary>
public interface IRequestValidator<in TRequest>
{
    /// <summary>The failures, as field and message; none when the request is valid.</summary>
    IEnumerable<KeyValuePair<string, string>> Validate(TRequest request);
}

/// <summary>Decides whether the current caller may make a request. The authorization service of WP-1.10 implements it.</summary>
public interface IRequestAuthorizer<in TRequest>
{
    /// <summary>Success, or the error that refuses the request.</summary>
    Task<Result> AuthorizeAsync(TRequest request, CancellationToken cancellationToken);
}

/// <summary>The rest of the pipeline, as a behaviour sees it.</summary>
public delegate Task<Result<TResult>> RequestHandlerDelegate<TResult>();

/// <summary>A step around the handling of every request.</summary>
public interface IPipelineBehavior<in TRequest, TResult>
    where TRequest : IRequest<TResult>
{
    /// <summary>Does the step and calls <paramref name="next"/>, or returns a failure instead.</summary>
    Task<Result<TResult>> HandleAsync(TRequest request, RequestHandlerDelegate<TResult> next, CancellationToken cancellationToken);
}

/// <summary>Hands commands and queries to their handlers through the behaviours.</summary>
public interface IDispatcher
{
    /// <summary>Sends a command to its handler.</summary>
    Task<Result<TResult>> SendAsync<TResult>(ICommand<TResult> command, CancellationToken cancellationToken);

    /// <summary>Sends a query to its handler.</summary>
    Task<Result<TResult>> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken cancellationToken);
}

/// <summary>
/// Resolves the one handler of a request and runs it inside the behaviours, outermost first, in the order they
/// were registered. <see cref="DispatchingServiceCollectionExtensions.AddPrismRagDispatching"/> registers
/// them in the documented order: telemetry, validation, authorization, unit of work.
/// </summary>
/// <param name="services">The scope of the request.</param>
public sealed class Dispatcher(IServiceProvider services) : IDispatcher
{
    private static readonly ConcurrentDictionary<(Type Request, Type Result), Delegate> _runners = new();

    /// <inheritdoc />
    public Task<Result<TResult>> SendAsync<TResult>(ICommand<TResult> command, CancellationToken cancellationToken) => RunAsync<TResult>(command, cancellationToken);

    /// <inheritdoc />
    public Task<Result<TResult>> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken cancellationToken) => RunAsync<TResult>(query, cancellationToken);

    private Task<Result<TResult>> RunAsync<TResult>(IRequest<TResult> request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var runner = _runners.GetOrAdd((request.GetType(), typeof(TResult)), static key =>
        {
            var isCommand = typeof(ICommand<>).MakeGenericType(key.Result).IsAssignableFrom(key.Request);
            var method = typeof(Dispatcher)
                .GetMethod(isCommand ? nameof(RunCommandAsync) : nameof(RunQueryAsync), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(key.Request, key.Result);
            return method.CreateDelegate<Func<IServiceProvider, object, CancellationToken, Task<Result<TResult>>>>();
        });
        return ((Func<IServiceProvider, object, CancellationToken, Task<Result<TResult>>>)runner)(services, request, cancellationToken);
    }

    private static Task<Result<TResult>> RunCommandAsync<TCommand, TResult>(IServiceProvider services, object request, CancellationToken cancellationToken)
        where TCommand : ICommand<TResult> =>
        PipelineAsync<TCommand, TResult>(services, (TCommand)request, () => Single<ICommandHandler<TCommand, TResult>, TCommand>(services).HandleAsync((TCommand)request, cancellationToken), cancellationToken);

    private static Task<Result<TResult>> RunQueryAsync<TQuery, TResult>(IServiceProvider services, object request, CancellationToken cancellationToken)
        where TQuery : IQuery<TResult> =>
        PipelineAsync<TQuery, TResult>(services, (TQuery)request, () => Single<IQueryHandler<TQuery, TResult>, TQuery>(services).HandleAsync((TQuery)request, cancellationToken), cancellationToken);

    private static Task<Result<TResult>> PipelineAsync<TRequest, TResult>(IServiceProvider services, TRequest request, RequestHandlerDelegate<TResult> handler, CancellationToken cancellationToken)
        where TRequest : IRequest<TResult>
    {
        foreach (var behavior in services.GetServices<IPipelineBehavior<TRequest, TResult>>().Reverse())
        {
            var next = handler;
            handler = () => behavior.HandleAsync(request, next, cancellationToken);
        }

        return handler();
    }

    private static THandler Single<THandler, TRequest>(IServiceProvider services)
    {
        var handlers = services.GetServices<THandler>().ToList();
        return handlers.Count == 1
            ? handlers[0]
            : throw new InvalidOperationException(handlers.Count == 0
                ? $"No handler is registered for {typeof(TRequest).FullName}. Register a {typeof(THandler).Name[..^2]} for it."
                : $"{handlers.Count} handlers are registered for {typeof(TRequest).FullName}; a request has exactly one.");
    }
}

/// <summary>Traces every request: one activity per request, tagged with its kind and outcome.</summary>
public sealed class TelemetryBehavior<TRequest, TResult> : IPipelineBehavior<TRequest, TResult>
    where TRequest : IRequest<TResult>
{
    /// <summary>The source of the activities.</summary>
    public static readonly ActivitySource Source = new("Prism.Rag.Dispatching");

    /// <inheritdoc />
    public async Task<Result<TResult>> HandleAsync(TRequest request, RequestHandlerDelegate<TResult> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        using var activity = Source.StartActivity(typeof(TRequest).Name);
        activity?.SetTag("prism.rag.request.kind", request is ICommand<TResult> ? "command" : "query");
        var result = await next().ConfigureAwait(false);
        if (result.IsFailure)
        {
            activity?.SetTag("prism.rag.error.code", result.Error.Code);
            activity?.SetStatus(ActivityStatusCode.Error, result.Error.Code);
        }

        return result;
    }
}

/// <summary>Runs every validator of the request and stops it with all their failures together.</summary>
/// <param name="validators">The validators of the request.</param>
public sealed class ValidationBehavior<TRequest, TResult>(IEnumerable<IRequestValidator<TRequest>> validators) : IPipelineBehavior<TRequest, TResult>
    where TRequest : IRequest<TResult>
{
    /// <inheritdoc />
    public Task<Result<TResult>> HandleAsync(TRequest request, RequestHandlerDelegate<TResult> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        var failures = validators.SelectMany(validator => validator.Validate(request)).ToList();
        return failures.Count == 0 ? next() : Task.FromResult(Result.Failure<TResult>(new ValidationError(failures)));
    }
}

/// <summary>Asks every authorizer of the request; the first refusal stops it.</summary>
/// <param name="authorizers">The authorizers of the request.</param>
public sealed class AuthorizationBehavior<TRequest, TResult>(IEnumerable<IRequestAuthorizer<TRequest>> authorizers) : IPipelineBehavior<TRequest, TResult>
    where TRequest : IRequest<TResult>
{
    /// <inheritdoc />
    public async Task<Result<TResult>> HandleAsync(TRequest request, RequestHandlerDelegate<TResult> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        foreach (var authorizer in authorizers)
        {
            var decision = await authorizer.AuthorizeAsync(request, cancellationToken).ConfigureAwait(false);
            if (decision.IsFailure)
            {
                return Result.Failure<TResult>(decision.Error);
            }
        }

        return await next().ConfigureAwait(false);
    }
}

/// <summary>
/// Saves what a successful command changed, as one transaction, and discards what a failed one changed. A command
/// changes the data of one module; changes in more than one are refused, since they could not be saved atomically.
/// Queries pass through.
/// </summary>
/// <param name="units">The units of work of the scope, one per module context.</param>
public sealed class UnitOfWorkBehavior<TRequest, TResult>(IEnumerable<IUnitOfWork> units) : IPipelineBehavior<TRequest, TResult>
    where TRequest : IRequest<TResult>
{
    /// <inheritdoc />
    public async Task<Result<TResult>> HandleAsync(TRequest request, RequestHandlerDelegate<TResult> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (request is not ICommand<TResult>)
        {
            return await next().ConfigureAwait(false);
        }

        var all = units.ToList();
        var result = await next().ConfigureAwait(false);
        var changed = all.Where(unit => unit.HasChanges).ToList();
        if (result.IsFailure)
        {
            changed.ForEach(unit => unit.DiscardChanges());
            return result;
        }

        if (changed.Count > 1)
        {
            changed.ForEach(unit => unit.DiscardChanges());
            throw new InvalidOperationException(
                $"{typeof(TRequest).Name} changed the data of {changed.Count} modules. A command changes one module's data; another module learns of it through an integration event.");
        }

        if (changed.Count == 1)
        {
            var saved = await changed[0].SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            if (saved.IsFailure)
            {
                return Result.Failure<TResult>(saved.Error);
            }
        }

        return result;
    }
}

/// <summary>Registers the dispatcher, its behaviours and handlers.</summary>
public static class DispatchingServiceCollectionExtensions
{
    /// <summary>Registers the dispatcher and the behaviours, in the order they run: telemetry, validation, authorization, unit of work.</summary>
    public static IServiceCollection AddPrismRagDispatching(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<IDispatcher, Dispatcher>();
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IPipelineBehavior<,>)))
        {
            return services;
        }

        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(TelemetryBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(AuthorizationBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(UnitOfWorkBehavior<,>));
        return services;
    }

    /// <summary>Registers every command handler, query handler and request validator declared in an assembly.</summary>
    public static IServiceCollection AddRequestHandlersFrom(this IServiceCollection services, Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(assembly);
        Type[] contracts = [typeof(ICommandHandler<,>), typeof(IQueryHandler<,>), typeof(IRequestValidator<>), typeof(IRequestAuthorizer<>)];
        foreach (var type in assembly.GetTypes().Where(type => type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false }))
        {
            foreach (var contract in type.GetInterfaces().Where(contract => contract.IsGenericType && contracts.Contains(contract.GetGenericTypeDefinition())))
            {
                services.AddScoped(contract, type);
            }
        }

        return services;
    }
}
