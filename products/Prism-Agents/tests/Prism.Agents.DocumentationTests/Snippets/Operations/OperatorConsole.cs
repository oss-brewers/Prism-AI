using Microsoft.AspNetCore.Builder;
using Prism.Agents.Server;

namespace Prism.Agents.DocumentationTests.Snippets.Operations;

// The code of docs/operations/operator-console.md. Each region is shown on the page; the documentation build compares them.
internal static class OperatorConsole
{
    public static void Map(WebApplication app, string consoleFolder)
    {
        #region map
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapPrismAgentsOperatorConsole(consoleFolder, apiPrefix: "/agents-api");   // served under /console
        app.MapPrismAgents("/agents-api").RequireAuthorization();
        #endregion
    }
}
