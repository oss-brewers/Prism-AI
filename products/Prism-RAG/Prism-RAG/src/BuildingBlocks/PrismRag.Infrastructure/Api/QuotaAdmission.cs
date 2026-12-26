using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Api;

/// <summary>The route starts new work that the workspace's quotas admit at the point given (FR-ADM-007).</summary>
/// <param name="Point">The admission point.</param>
public sealed record QuotaAdmissionEndpoint(QuotaAdmissionPoint Point);

/// <summary>
/// Admits a route's work against the quotas of the workspace it acts in, before the handler runs (design document 07,
/// section 6): a quota at its hard limit answers 429 with <see cref="QuotaErrorCodes.Exceeded"/>. An upload's demand is
/// the length its request declares and one document. A host without the quota service admits everything.
/// </summary>
public sealed class QuotaAdmissionFilter : IEndpointFilter
{
    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var http = context.HttpContext;
        if (http.GetEndpoint()?.Metadata.GetMetadata<QuotaAdmissionEndpoint>() is not { } admission
            || http.RequestServices.GetService<IQuotaService>() is not { } quotas
            || WorkspaceOf(http) is not { } workspace)
        {
            return await next(context).ConfigureAwait(false);
        }

        var demand = admission.Point == QuotaAdmissionPoint.Upload ? new QuotaDemand(http.Request.ContentLength ?? 0, 1) : QuotaDemand.None;
        var admitted = await quotas.AdmitAsync(workspace, admission.Point, demand, http.RequestAborted).ConfigureAwait(false);
        return admitted.IsFailure ? admitted.Error.ToProblem() : await next(context).ConfigureAwait(false);
    }

    // The workspace the route names, else the one the request acts in.
    private static WorkspaceId? WorkspaceOf(HttpContext http) =>
        http.Request.RouteValues.TryGetValue(WorkspaceResourceResolver.RouteValue, out var named) && WorkspaceId.TryParse(named?.ToString(), out var routed)
            ? routed
            : http.RequestServices.GetService<IKnowledgeContext>()?.Current;
}

/// <summary>Declares the admission of a route's work against the quotas.</summary>
public static class QuotaAdmissionFilters
{
    /// <summary>The route's work is admitted against the quotas the point checks before its handler runs.</summary>
    public static TBuilder RequireQuota<TBuilder>(this TBuilder builder, QuotaAdmissionPoint point)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new QuotaAdmissionEndpoint(point)).AddEndpointFilter<TBuilder, QuotaAdmissionFilter>();
}
