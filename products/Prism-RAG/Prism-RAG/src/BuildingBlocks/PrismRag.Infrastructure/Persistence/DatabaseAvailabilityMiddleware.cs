using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel;

namespace PrismRag.Infrastructure.Persistence;

/// <summary>
/// Ends an API request with <c>503 database.unavailable</c> when the database does not answer (D-R1-03, NFR-AVAIL-008),
/// instead of holding it for each command's timeout and answering 500: a request that arrives while
/// <see cref="DatabaseAvailability"/> says the database is lost is refused at once; one under way when it is found lost is
/// cancelled (its <see cref="HttpContext.RequestAborted"/> is linked to <see cref="DatabaseAvailability.Lost"/>); one
/// whose own command found the database unreachable is answered 503 too, and wakes the monitor to ask the database at once,
/// without taking it for lost on that failure alone (D-R1-63). Only the API surfaces are concerned; health, the API description and
/// the web client's files are not.
/// </summary>
public sealed partial class DatabaseAvailabilityMiddleware(DatabaseAvailability availability, ILogger<DatabaseAvailabilityMiddleware> logger) : IMiddleware
{
    /// <summary>The code of the problem.</summary>
    public const string UnavailableCode = "database.unavailable";

    /// <summary>The seconds a client is asked to wait before it tries again.</summary>
    public const int RetryAfterSeconds = 5;

    private static readonly string[] _surfaces = ["/api", "/openai", "/mcp"];

    /// <inheritdoc />
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (!_surfaces.Any(surface => context.Request.Path.StartsWithSegments(surface, StringComparison.OrdinalIgnoreCase)))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (!availability.IsAvailable)
        {
            await WriteAsync(context).ConfigureAwait(false);
            return;
        }

        var aborted = context.RequestAborted;
        var lost = availability.Lost;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(aborted, lost);
        var found = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = lost.Register(() => found.TrySetResult());
        context.RequestAborted = linked.Token;
        try
        {
            var pipeline = next(context);
            if (await Task.WhenAny(pipeline, found.Task).ConfigureAwait(false) == pipeline || context.Response.HasStarted)
            {
                await pipeline.ConfigureAwait(false);
                return;
            }

            // The database was found lost while the request waited on it. A command cancelled on a server that does not
            // answer can wait for its timeout all the same, so the answer is sent now and the request left to end on its own.
            context.RequestAborted = aborted;
            LogAnsweredEarly(logger, context.Request.Path);
            await WriteAsync(context).ConfigureAwait(false);
            await context.Response.CompleteAsync().ConfigureAwait(false);
            try
            {
                await pipeline.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The request's own end, after its answer: nothing more can be told to the caller.
            }
        }
        catch (Exception exception) when (!aborted.IsCancellationRequested && !context.Response.HasStarted && (lost.IsCancellationRequested || DatabaseAvailability.IsUnavailability(exception)))
        {
            if (!lost.IsCancellationRequested)
            {
                // This request's own failure: it is answered 503, and the monitor asks the database at once (D-R1-63).
                availability.ReportSuspected(exception.Message);
            }

            context.RequestAborted = aborted;
            context.Response.Clear();
            await WriteAsync(context).ConfigureAwait(false);
        }
        finally
        {
            context.RequestAborted = aborted;
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The database was found not to answer while {Path} waited on it: answered 503 at once")]
    private static partial void LogAnsweredEarly(ILogger logger, string path);

    private static async Task WriteAsync(HttpContext context)
    {
        var problem = ProblemMapping.ToProblemDetails(Error.DependencyFailed(UnavailableCode, "The database does not answer. Try again shortly."));
        context.Response.StatusCode = problem.Status ?? StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        if (context.RequestServices.GetService<IProblemDetailsService>() is { } problems)
        {
            await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem }).ConfigureAwait(false);
        }
    }
}

/// <summary>Registers and adds <see cref="DatabaseAvailabilityMiddleware"/> and the monitor that feeds it.</summary>
public static class DatabaseAvailabilityExtensions
{
    /// <summary>
    /// Registers the database's availability, its monitor and the middleware, when the host has a database
    /// (<see cref="RelationalStoreHealthCheck"/> registered by <c>AddPrismRagPersistence</c>).
    /// </summary>
    public static IServiceCollection AddPrismRagDatabaseAvailability(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<DatabaseAvailability>();
        services.TryAddSingleton<DatabaseAvailabilityMiddleware>();
        if (services.Any(descriptor => descriptor.ServiceType == typeof(RelationalStoreHealthCheck)))
        {
            services.AddHostedService<DatabaseAvailabilityMonitor>();
        }

        return services;
    }

    /// <summary>Adds the middleware; before authentication, which reads the database.</summary>
    public static IApplicationBuilder UsePrismRagDatabaseAvailability(this IApplicationBuilder app) => app.UseMiddleware<DatabaseAvailabilityMiddleware>();
}
