using Prism.Studio.Kernel;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Domain;

/// <summary>An app as a resource a permission is checked on (L08, section 3.1): its owner, its sharing (an app open to members is shared with the
/// workspace) and its solution as its parent, so that a grant on the solution reaches it.</summary>
public static class AppResources
{
    /// <summary>The app's resource.</summary>
    public static ResourceRef Of(App app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return new ResourceRef(ResourceKinds.App, app.Id.ToString())
        {
            Owner = app.OwnerUserId,
            Sharing = app.Access == AppAccess.Members ? SharingScope.Workspace : SharingScope.Private,
            Parent = new ResourceRef(ResourceKinds.Solution, app.SolutionId.ToString()),
        };
    }
}
