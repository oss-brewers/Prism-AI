using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Access;
using System.Linq.Expressions;
using Microsoft.AspNetCore.Http;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Tests;

/// <summary>
/// Who sees a pipeline (FR-ID-024): the pipelines granted to the caller are matched by their ids, an id that is not one
/// is passed over; and a route that names no pipeline resolves to none, before anything is read.
/// </summary>
[Trait("Category", "Unit")]
public sealed class PipelineAccessTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    private static IngestionPipeline Pipeline(string name) =>
        IngestionPipeline.Create(Guid.CreateVersion7(), WorkspaceId.New(), UserId.New(), name, null, SharingScope.Private, "{}", "hash", _now).Value;

    [Fact]
    public async Task The_readable_pipelines__are_those_whose_ids_the_grants_name__and_an_id_that_is_not_a_guid_matches_none()
    {
        var granted = Pipeline("Granted");
        var other = Pipeline("Other");
        var permissions = new Grants([granted.Id.ToString(), "not-a-guid", string.Empty]);

        var readable = await PrismRag.Ingestion.Application.Pipelines.ReadableAsync(permissions, new[] { granted, other }.AsQueryable(), TestContext.Current.CancellationToken);

        readable.Should().ContainSingle().Which.Name.Should().Be("Granted");
        permissions.Kind.Should().Be(PipelineResources.Kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-guid")]
    public async Task A_route_that_names_no_pipeline__resolves_to_none(string? routeValue)
    {
        var http = new DefaultHttpContext();
        if (routeValue is not null)
        {
            http.Request.RouteValues[PipelineResources.RouteValue] = routeValue;
        }

        IResourceRefResolver resolver = new PipelineRefResolver(null!);

        (await resolver.ResolveAsync(http, TestContext.Current.CancellationToken)).Should().BeNull();
        resolver.Kind.Should().Be(PipelineResources.Kind);
    }

    [Fact]
    public void A_pipelines_reference__carries_its_workspace_owner_and_sharing_scope()
    {
        var pipeline = Pipeline("Contracts");

        var reference = PipelineResources.Reference(pipeline);

        reference.Should().Be(new ResourceRef(pipeline.WorkspaceId, PipelineResources.Kind, pipeline.Id.ToString(), pipeline.OwnerUserId, SharingScope.Private));
    }

    // A caller who holds grants on the ids given: the list keeps what the module's test of those ids keeps.
    private sealed class Grants(IReadOnlyCollection<string> ids) : IPermissionService, IKnowledgeAuthorizer
    {
        public string? Kind { get; private set; }

        public ValueTask<IQueryable<T>> FilterReadableAsync<T>(IQueryable<T> source, string kind, Func<IReadOnlyCollection<string>, Expression<Func<T, bool>>> granted, CancellationToken cancellationToken)
            where T : class, IShareable
        {
            Kind = kind;
            return ValueTask.FromResult(source.Where(granted(ids)));
        }

        public ValueTask<PermissionDecision> DecideAsync(Permission permission, ResourceRef resource, string? scope, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<bool> CanAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<Result> EnsureAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken) => throw new NotSupportedException();

        public IQueryable<T> FilterReadable<T>(IQueryable<T> source)
            where T : class, IShareable => throw new NotSupportedException();
    }
}
