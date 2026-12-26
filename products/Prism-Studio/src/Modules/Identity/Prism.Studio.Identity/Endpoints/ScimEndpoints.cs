using PrismRag.Abstractions.Access;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Endpoints;

/// <summary>What the SCIM endpoints share: the base address of the resources, reading a body, and writing an outcome.</summary>
internal static class ScimHttp
{
    /// <summary>The largest SCIM request body read, in bytes: a group of some thousands of members.</summary>
    public const int MaximumBody = 1024 * 1024;

    public static string BaseUrl(HttpContext context) => $"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}{ScimSchemas.BasePath}";

    /// <summary>The body as a JSON object, or the SCIM error of one that is not.</summary>
    public static async Task<(JsonObject? Body, ScimOutcome? Refused)> ReadAsync(HttpContext context, CancellationToken cancellationToken)
    {
        try
        {
            if (context.Request.ContentLength > MaximumBody)
            {
                return (null, ScimOutcome.Of(new ScimError(413, null, "The request is too large.")));
            }

            var node = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: cancellationToken).ConfigureAwait(false);
            return node is JsonObject body ? (body, null) : (null, ScimOutcome.Of(ScimError.InvalidSyntax("The body is a JSON object.")));
        }
        catch (JsonException)
        {
            return (null, ScimOutcome.Of(ScimError.InvalidSyntax("The body is not JSON.")));
        }
    }

    public static IResult Write(ScimOutcome outcome) => new ScimResult(outcome);

    public static ScimPage Page(HttpContext context) =>
        ScimPage.Of(Integer(context.Request.Query["startIndex"]), Integer(context.Request.Query["count"]));

    /// <summary>Whether the members are asked for: not when <c>excludedAttributes</c> names them.</summary>
    public static bool WithMembers(HttpContext context) =>
        !context.Request.Query["excludedAttributes"].ToString().Split(',', StringSplitOptions.TrimEntries).Contains("members", StringComparer.OrdinalIgnoreCase);

    private static int? Integer(string? text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    // A SCIM answer in application/scim+json, with the address of a resource created.
    private sealed class ScimResult(ScimOutcome outcome) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = outcome.Status;
            if (outcome.Location is { } location)
            {
                httpContext.Response.Headers.Location = location;
            }

            if (outcome.Body is { } body)
            {
                httpContext.Response.ContentType = ScimSchemas.MediaType;
                await httpContext.Response.WriteAsync(body.ToJsonString(), httpContext.RequestAborted).ConfigureAwait(false);
            }
        }
    }
}

/// <summary>
/// <c>/api/v1/scim/v2/Users</c> (FR-ID-007; RFC 7644, section 3): list with <c>filter</c>, <c>startIndex</c> and
/// <c>count</c>; get; create; replace (PUT); patch (PATCH, such as <c>active</c> set to false, which deactivates); delete.
/// Only an identity provider's provisioning token opens them.
/// </summary>
internal static class ScimUsersEndpoint
{
    public static void Map(RouteGroupBuilder scim)
    {
        var users = scim.MapGroup("/Users");
        users.MapGet("/", ListAsync).WithName("ScimListUsers").RequireProvisioningToken("An identity provider finds and lists the users.");
        users.MapGet("/{id}", GetAsync).WithName("ScimGetUser").RequireProvisioningToken("An identity provider reads a user.");
        users.MapPost("/", CreateAsync).WithName("ScimCreateUser").RequireProvisioningToken("An identity provider creates a user.").Audited("scim.user_create", "user");
        users.MapPut("/{id}", ReplaceAsync).WithName("ScimReplaceUser").RequireProvisioningToken("An identity provider replaces a user's attributes.").Audited("scim.user_update", "user", "id");
        users.MapPatch("/{id}", PatchAsync).WithName("ScimPatchUser").RequireProvisioningToken("An identity provider changes or deactivates a user.").Audited("scim.user_update", "user", "id");
        users.MapDelete("/{id}", DeleteAsync).WithName("ScimDeleteUser").RequireProvisioningToken("An identity provider deletes a user.").Audited("scim.user_delete", "user", "id");
    }

    private static async Task<IResult> ListAsync(HttpContext context, ScimUserService users, string? filter = null) =>
        ScimHttp.Write(await users.ListAsync(filter, ScimHttp.Page(context), ScimHttp.BaseUrl(context), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> GetAsync(string id, HttpContext context, ScimUserService users) =>
        ScimHttp.Write(await users.GetAsync(id, ScimHttp.BaseUrl(context), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> CreateAsync(HttpContext context, ScimUserService users)
    {
        var (body, refused) = await ScimHttp.ReadAsync(context, context.RequestAborted).ConfigureAwait(false);
        if (body is null)
        {
            return ScimHttp.Write(refused!);
        }

        var outcome = await users.CreateAsync(body, ScimHttp.BaseUrl(context), context.RequestAborted).ConfigureAwait(false);
        if (outcome.Body?["id"]?.GetValue<string>() is { } id && outcome.Status == StatusCodes.Status201Created)
        {
            context.SetAuditTarget(id);
        }

        return ScimHttp.Write(outcome);
    }

    private static async Task<IResult> ReplaceAsync(string id, HttpContext context, ScimUserService users)
    {
        var (body, refused) = await ScimHttp.ReadAsync(context, context.RequestAborted).ConfigureAwait(false);
        return ScimHttp.Write(body is null ? refused! : await users.ReplaceAsync(id, body, ScimHttp.BaseUrl(context), context.RequestAborted).ConfigureAwait(false));
    }

    private static async Task<IResult> PatchAsync(string id, HttpContext context, ScimUserService users)
    {
        var (body, refused) = await ScimHttp.ReadAsync(context, context.RequestAborted).ConfigureAwait(false);
        return ScimHttp.Write(body is null ? refused! : await users.PatchAsync(id, body, ScimHttp.BaseUrl(context), context.RequestAborted).ConfigureAwait(false));
    }

    private static async Task<IResult> DeleteAsync(string id, HttpContext context, ScimUserService users) =>
        ScimHttp.Write(await users.DeleteAsync(id, context.RequestAborted).ConfigureAwait(false));
}

/// <summary>
/// <c>/api/v1/scim/v2/Groups</c> (FR-ID-007): list with <c>filter</c>, paging and <c>excludedAttributes=members</c>;
/// get; create; replace; patch members and names; delete. A platform administrator maps a group to workspace roles
/// (<c>/api/v1/admin/groups</c>); a change of members takes effect in those workspaces at once.
/// </summary>
internal static class ScimGroupsEndpoint
{
    public static void Map(RouteGroupBuilder scim)
    {
        var groups = scim.MapGroup("/Groups");
        groups.MapGet("/", ListAsync).WithName("ScimListGroups").RequireProvisioningToken("An identity provider finds and lists the groups.");
        groups.MapGet("/{id}", GetAsync).WithName("ScimGetGroup").RequireProvisioningToken("An identity provider reads a group.");
        groups.MapPost("/", CreateAsync).WithName("ScimCreateGroup").RequireProvisioningToken("An identity provider creates a group.").Audited("scim.group_create", "group");
        groups.MapPut("/{id}", ReplaceAsync).WithName("ScimReplaceGroup").RequireProvisioningToken("An identity provider replaces a group.").Audited("scim.group_update", "group", "id");
        groups.MapPatch("/{id}", PatchAsync).WithName("ScimPatchGroup").RequireProvisioningToken("An identity provider changes a group's members or name.").Audited("scim.group_update", "group", "id");
        groups.MapDelete("/{id}", DeleteAsync).WithName("ScimDeleteGroup").RequireProvisioningToken("An identity provider deletes a group.").Audited("scim.group_delete", "group", "id");
    }

    private static async Task<IResult> ListAsync(HttpContext context, ScimGroupService groups, string? filter = null) =>
        ScimHttp.Write(await groups.ListAsync(filter, ScimHttp.Page(context), ScimHttp.WithMembers(context), ScimHttp.BaseUrl(context), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> GetAsync(string id, HttpContext context, ScimGroupService groups) =>
        ScimHttp.Write(await groups.GetAsync(id, ScimHttp.WithMembers(context), ScimHttp.BaseUrl(context), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> CreateAsync(HttpContext context, ScimGroupService groups)
    {
        var (body, refused) = await ScimHttp.ReadAsync(context, context.RequestAborted).ConfigureAwait(false);
        if (body is null)
        {
            return ScimHttp.Write(refused!);
        }

        var outcome = await groups.CreateAsync(body, ScimHttp.BaseUrl(context), context.RequestAborted).ConfigureAwait(false);
        if (outcome.Body?["id"]?.GetValue<string>() is { } id && outcome.Status == StatusCodes.Status201Created)
        {
            context.SetAuditTarget(id);
        }

        return ScimHttp.Write(outcome);
    }

    private static async Task<IResult> ReplaceAsync(string id, HttpContext context, ScimGroupService groups)
    {
        var (body, refused) = await ScimHttp.ReadAsync(context, context.RequestAborted).ConfigureAwait(false);
        return ScimHttp.Write(body is null ? refused! : await groups.ReplaceAsync(id, body, ScimHttp.BaseUrl(context), context.RequestAborted).ConfigureAwait(false));
    }

    private static async Task<IResult> PatchAsync(string id, HttpContext context, ScimGroupService groups)
    {
        var (body, refused) = await ScimHttp.ReadAsync(context, context.RequestAborted).ConfigureAwait(false);
        return ScimHttp.Write(body is null ? refused! : await groups.PatchAsync(id, body, ScimHttp.BaseUrl(context), context.RequestAborted).ConfigureAwait(false));
    }

    private static async Task<IResult> DeleteAsync(string id, HttpContext context, ScimGroupService groups) =>
        ScimHttp.Write(await groups.DeleteAsync(id, context.RequestAborted).ConfigureAwait(false));
}

/// <summary>
/// The SCIM endpoints (FR-ID-007) under <c>/api/v1/scim/v2</c>, kept out of the API description (SCIM describes itself:
/// <c>ServiceProviderConfig</c>, <c>ResourceTypes</c>, <c>Schemas</c>); and the administration of provisioning tokens
/// and group roles under <c>/api/v1/admin</c>, for platform administrators.
/// </summary>
internal static class ScimEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var scim = endpoints.MapGroup(ScimSchemas.BasePath).WithTags("SCIM").ExcludeFromDescription().Protected();
        ScimUsersEndpoint.Map(scim);
        ScimGroupsEndpoint.Map(scim);
        scim.MapGet("/ServiceProviderConfig", (HttpContext context) => ScimHttp.Write(ScimOutcome.Ok(ServiceProviderConfig(context))))
            .WithName("ScimServiceProviderConfig").RequireProvisioningToken("An identity provider reads what the SCIM service supports.");
        scim.MapGet("/ResourceTypes", (HttpContext context) => ScimHttp.Write(ScimOutcome.Ok(ResourceTypes(context))))
            .WithName("ScimResourceTypes").RequireProvisioningToken("An identity provider reads the resource types.");
        scim.MapGet("/Schemas", () => ScimHttp.Write(ScimOutcome.Ok(Schemas())))
            .WithName("ScimSchemas").RequireProvisioningToken("An identity provider reads the schemas.");

        var tokens = endpoints.MapApiGroup("admin/scim/tokens", "Administration").Protected();
        tokens.MapGet("/", ListTokensAsync).WithName("ListScimTokens").Produces<IReadOnlyList<ScimTokenResponse>>()
            .RequirePlatformAdmin("The identity providers' provisioning tokens.");
        tokens.MapPost("/", CreateTokenAsync).WithName("CreateScimToken").Produces<CreatedScimTokenResponse>(StatusCodes.Status201Created)
            .RequirePlatformAdmin("Makes a provisioning token for an identity provider.").Audited("admin.scim_token_create", "scim_token");
        tokens.MapDelete("/{tokenId}", RevokeTokenAsync).WithName("RevokeScimToken").Produces(StatusCodes.Status204NoContent)
            .RequirePlatformAdmin("Revokes a provisioning token.").Audited("admin.scim_token_revoke", "scim_token", "tokenId");

        var groups = endpoints.MapApiGroup("admin/groups", "Administration").Protected();
        groups.MapGet("/", ListGroupsAsync).WithName("ListGroups").Produces<IReadOnlyList<GroupResponse>>()
            .RequirePlatformAdmin("The groups the identity providers provisioned, with the roles they grant.");
        groups.MapPut("/{groupId}/roles", SetRolesAsync).WithName("SetGroupRoles").Produces<GroupResponse>()
            .RequirePlatformAdmin("Maps a group to roles in workspaces.").Audited("admin.group_roles_change", "group", "groupId");
    }

    private static async Task<IResult> ListTokensAsync(HttpContext context, IDispatcher dispatcher) =>
        (await dispatcher.QueryAsync(new ListScimTokensQuery(), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> CreateTokenAsync(CreateScimTokenRequest request, HttpContext context, IDispatcher dispatcher)
    {
        if (!UserId.TryParse(context.User.FindFirstValue(PrismRagClaimTypes.UserId), out var administrator))
        {
            return Error.Unauthenticated(IdentityErrorCodes.Required, "Sign in first.").ToProblem();
        }

        var result = await dispatcher.SendAsync(new CreateScimTokenCommand(administrator, request.Name, request.ExpiresAt), context.RequestAborted).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        context.SetAuditTarget(result.Value.Token.Id.ToString());
        var answer = result.Value with { ScimBaseUrl = result.Value.ScimBaseUrl.StartsWith("http", StringComparison.Ordinal) ? result.Value.ScimBaseUrl : ScimHttp.BaseUrl(context) };
        return Results.Created(new Uri($"/api/v1/admin/scim/tokens/{result.Value.Token.Id}", UriKind.Relative), answer);
    }

    private static async Task<IResult> RevokeTokenAsync(string tokenId, HttpContext context, IDispatcher dispatcher)
    {
        if (!Guid.TryParse(tokenId, out var id))
        {
            return Error.NotFound(IdentityErrorCodes.ScimTokenNotFound, "There is no provisioning token with this id.").ToProblem();
        }

        var result = await dispatcher.SendAsync(new RevokeScimTokenCommand(id), context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure ? result.Error.ToProblem() : Results.NoContent();
    }

    private static async Task<IResult> ListGroupsAsync(HttpContext context, IDispatcher dispatcher) =>
        (await dispatcher.QueryAsync(new ListGroupsQuery(), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> SetRolesAsync(string groupId, SetGroupRolesRequest request, HttpContext context, IDispatcher dispatcher) =>
        Guid.TryParse(groupId, out var id)
            ? (await dispatcher.SendAsync(new SetGroupRolesCommand(id, request.Roles), context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : Error.NotFound(IdentityErrorCodes.GroupNotFound, "There is no group with this id.").ToProblem();

    // What the service supports (RFC 7643, section 5): PATCH and filtering, no bulk, sorting, entity tags or password change.
    private static JsonObject ServiceProviderConfig(HttpContext context) => new()
    {
        ["schemas"] = new JsonArray(ScimSchemas.ServiceProviderConfig),
        ["documentationUri"] = "https://github.com/oss-brewers/Prism-RAG/blob/master/Prism-RAG/docs/guide/administration.md",
        ["patch"] = new JsonObject { ["supported"] = true },
        ["bulk"] = new JsonObject { ["supported"] = false, ["maxOperations"] = 0, ["maxPayloadSize"] = 0 },
        ["filter"] = new JsonObject { ["supported"] = true, ["maxResults"] = ScimPage.MaximumCount },
        ["changePassword"] = new JsonObject { ["supported"] = false },
        ["sort"] = new JsonObject { ["supported"] = false },
        ["etag"] = new JsonObject { ["supported"] = false },
        ["authenticationSchemes"] = new JsonArray(new JsonObject
        {
            ["type"] = "oauthbearertoken",
            ["name"] = "Provisioning token",
            ["description"] = "A token a platform administrator makes, sent as Authorization: Bearer.",
            ["primary"] = true,
        }),
        ["meta"] = new JsonObject { ["resourceType"] = "ServiceProviderConfig", ["location"] = $"{ScimHttp.BaseUrl(context)}/ServiceProviderConfig" },
    };

    private static JsonObject ResourceTypes(HttpContext context)
    {
        var baseUrl = ScimHttp.BaseUrl(context);
        JsonObject Type(string name, string endpoint, string schema) => new()
        {
            ["schemas"] = new JsonArray(ScimSchemas.ResourceType),
            ["id"] = name,
            ["name"] = name,
            ["endpoint"] = endpoint,
            ["schema"] = schema,
            ["meta"] = new JsonObject { ["resourceType"] = "ResourceType", ["location"] = $"{baseUrl}/ResourceTypes/{name}" },
        };

        return new ScimPage(1, 2).List(2, [Type("User", "/Users", ScimSchemas.User), Type("Group", "/Groups", ScimSchemas.Group)]);
    }

    // The attributes the platform keeps, by schema: what an identity provider's attribute mapping can rely on.
    private static JsonObject Schemas()
    {
        JsonObject Attribute(string name, string type = "string", bool required = false, bool multiValued = false, string mutability = "readWrite", string uniqueness = "none") => new()
        {
            ["name"] = name,
            ["type"] = type,
            ["multiValued"] = multiValued,
            ["required"] = required,
            ["caseExact"] = false,
            ["mutability"] = mutability,
            ["returned"] = "default",
            ["uniqueness"] = uniqueness,
        };

        JsonObject Schema(string id, string name, params JsonObject[] attributes) => new()
        {
            ["schemas"] = new JsonArray(ScimSchemas.Schema),
            ["id"] = id,
            ["name"] = name,
            ["attributes"] = new JsonArray(attributes),
        };

        return new ScimPage(1, 2).List(2,
        [
            Schema(ScimSchemas.User, "User", Attribute("userName", required: true, uniqueness: "server"), Attribute("displayName"), Attribute("name", "complex"), Attribute("emails", "complex", multiValued: true), Attribute("active", "boolean"), Attribute("externalId"), Attribute("groups", "complex", multiValued: true, mutability: "readOnly")),
            Schema(ScimSchemas.Group, "Group", Attribute("displayName", required: true, uniqueness: "server"), Attribute("externalId"), Attribute("members", "complex", multiValued: true)),
        ]);
    }
}
