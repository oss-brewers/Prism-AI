using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace PrismRag.Testing.ApiHost;

/// <summary>A module's database model against its migrations, for the module's own tests.</summary>
public static class ModuleModel
{
    /// <summary>
    /// Whether the model the module's code describes differs from its last migration: a table, column, length or index.
    /// The model is made anew for each call. EF Core otherwise makes it once in a process and shares it, so that a mutation
    /// run, which changes the code again and again in one process, compared the first one every time (D-R1-74).
    /// </summary>
    /// <param name="context">A context of the module, as <c>ModuleContexts</c> makes it; no connection is opened.</param>
    public static bool HasPendingChanges(DbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = new DbContextOptionsBuilder((DbContextOptions)context.GetService<IDbContextOptions>()).EnableServiceProviderCaching(false).Options;
        using var anew = (DbContext)Activator.CreateInstance(context.GetType(), options)!;
        return anew.Database.HasPendingModelChanges();
    }
}
