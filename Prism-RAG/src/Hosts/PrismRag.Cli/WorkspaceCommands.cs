using System.CommandLine;

namespace PrismRag.Cli;

/// <summary><c>workspace list</c> and <c>workspace use</c>.</summary>
internal static class WorkspaceCommands
{
    public static Command Build(CliEnvironment environment)
    {
        var workspace = new Command("workspace", "List your workspaces and choose the one commands act in.");
        workspace.Add(List(environment));
        workspace.Add(Use(environment));
        return workspace;
    }

    private static Command List(CliEnvironment environment)
    {
        var command = new Command("list", "List the workspaces you are a member of; the one commands act in is marked.");
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            using var connected = context.Connect(profile);
            var workspaces = await connected.Client.V1.Workspaces.GetAsync(cancellationToken: cancellationToken) ?? [];
            var current = profile.Workspace ?? workspaces.FirstOrDefault(workspace => workspace.IsPersonal == true)?.Id;
            context.Output.Rows(
                [.. workspaces.Select(workspace => new { id = workspace.Id, name = workspace.Name, role = workspace.Role, personal = workspace.IsPersonal ?? false, current = workspace.Id == current })],
                ("", row => row.current ? "*" : string.Empty),
                ("Id", row => row.id),
                ("Name", row => row.name),
                ("Role", row => row.role),
                ("Personal", row => row.personal ? "yes" : string.Empty));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Use(CliEnvironment environment)
    {
        var target = new Argument<string>("workspace") { Description = "The workspace's id or name; personal for your personal workspace." };
        var command = new Command("use", "Make later commands act in a workspace.") { target };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            var wanted = context.Parsed.GetValue(target)!;
            using var connected = context.Connect(profile);
            var workspaces = await connected.Client.V1.Workspaces.GetAsync(cancellationToken: cancellationToken) ?? [];
            var chosen = string.Equals(wanted, "personal", StringComparison.OrdinalIgnoreCase)
                ? workspaces.FirstOrDefault(workspace => workspace.IsPersonal == true)
                : workspaces.FirstOrDefault(workspace => workspace.Id == wanted)
                  ?? workspaces.SingleOrDefault(workspace => string.Equals(workspace.Name, wanted, StringComparison.OrdinalIgnoreCase));
            if (chosen is null)
            {
                throw new CliException($"You are not a member of a workspace '{wanted}'. See yours with: prismrag workspace list{context.ProfileArgument}");
            }

            profile.Workspace = chosen.IsPersonal == true ? null : chosen.Id;
            context.Save();
            context.Output.Result(new { id = chosen.Id, name = chosen.Name }, $"Commands now act in {chosen.Name}.");
            return CliExitCodes.Success;
        }));
        return command;
    }
}
