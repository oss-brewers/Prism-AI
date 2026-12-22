using System.Security.Claims;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Testing.Infrastructure;

/// <summary>
/// A workspace for a test: an id of its own, so that tests that share a store never see one another's data.
/// The ambient part (making it the current workspace of a request) arrives with the identity module.
/// </summary>
/// <param name="Id">The id of the workspace.</param>
/// <param name="Name">Its name.</param>
public sealed record TestWorkspace(WorkspaceId Id, string Name)
{
    /// <summary>A new workspace.</summary>
    public static TestWorkspace Create(string name = "Test workspace") => new(WorkspaceId.New(), name);

    /// <summary>The id of a new dataset in this workspace.</summary>
    public static DatasetId NewDataset() => DatasetId.New();

    /// <summary>The search scope of some datasets of this workspace.</summary>
    public IndexScope ScopeOf(params DatasetId[] datasets) => new(Id, datasets);

    /// <summary>A member of this workspace.</summary>
    public TestPrincipal Member(WorkspaceRole role = WorkspaceRole.Editor, string name = "Test user") => new(UserId.New(), Id, role, name);
}

/// <summary>A user for a test, with a role in one workspace.</summary>
/// <param name="Id">The id of the user.</param>
/// <param name="Workspace">The workspace the user acts in.</param>
/// <param name="Role">The role of the user in that workspace.</param>
/// <param name="Name">The display name.</param>
public sealed record TestPrincipal(UserId Id, WorkspaceId Workspace, WorkspaceRole Role, string Name)
{
    /// <summary>The claim that carries the workspace.</summary>
    public const string WorkspaceClaim = "prismrag:workspace";

    /// <summary>The claim that carries the role in that workspace.</summary>
    public const string RoleClaim = "prismrag:role";

    /// <summary>The principal as the web host sees an authenticated user.</summary>
    public ClaimsPrincipal ToClaimsPrincipal() => new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, Id.ToString()),
            new Claim(ClaimTypes.Name, Name),
            new Claim(WorkspaceClaim, Workspace.ToString()),
            new Claim(RoleClaim, Role.ToWireName()),
        ],
        authenticationType: "Test"));
}
