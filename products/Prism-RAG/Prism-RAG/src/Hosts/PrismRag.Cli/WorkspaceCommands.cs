using System.CommandLine;

namespace PrismRag.Cli;

/// <summary><c>workspace list</c>, <c>workspace use</c> and <c>workspace members list|invite|remove</c>.</summary>
internal static class WorkspaceCommands
{
    public static Command Build(CliEnvironment environment)
    {
        var workspace = new Command("workspace", "List your workspaces, choose the one commands act in, and manage its members.");
        workspace.Add(List(environment));
        workspace.Add(Use(environment));
        var members = new Command("members", "The members of the workspace commands act in: list them, invite one, remove one.");
        members.Add(ListMembers(environment));
        members.Add(Invite(environment));
        members.Add(Remove(environment));
        workspace.Add(members);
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

    // The workspace commands act in: the profile's, or the personal one.
    private static async Task<string> CurrentAsync(PrismRag.Client.PrismRagClient client, Profile profile, CancellationToken cancellationToken)
    {
        if (profile.Workspace is { Length: > 0 } chosen)
        {
            return chosen;
        }

        var workspaces = await client.V1.Workspaces.GetAsync(cancellationToken: cancellationToken) ?? [];
        return workspaces.FirstOrDefault(workspace => workspace.IsPersonal == true)?.Id ?? throw new CliException("You have no personal workspace yet; try again in a moment.");
    }

    private static Command ListMembers(CliEnvironment environment)
    {
        var command = new Command("list", "List the members of the workspace with their roles.");
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            using var api = new DatasetCommands.Api(context.Connect(profile));
            var id = await CurrentAsync(api.Client, profile, cancellationToken);
            var members = await api.SendAsync(HttpMethod.Get, $"api/v1/workspaces/{id}/members", cancellationToken: cancellationToken);
            context.Output.Rows(
                [.. DatasetCommands.Items(members)],
                ("User", row => DatasetCommands.Text(row, "userId")),
                ("Email", row => DatasetCommands.Text(row, "email")),
                ("Name", row => DatasetCommands.Text(row, "displayName")),
                ("Role", row => DatasetCommands.Text(row, "role")));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Invite(CliEnvironment environment)
    {
        var email = new Option<string>("--email") { Description = "The address to invite.", Required = true };
        var role = new Option<string?>("--role") { Description = "owner, admin, editor, member or viewer; member when not given." };
        var command = new Command("invite", "Invite someone to the workspace; they join when they accept the invitation's link.") { email, role };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            using var api = new DatasetCommands.Api(context.Connect(profile));
            var id = await CurrentAsync(api.Client, profile, cancellationToken);
            var invitation = await api.SendAsync(HttpMethod.Post, $"api/v1/workspaces/{id}/invitations", new { email = context.Parsed.GetValue(email), role = context.Parsed.GetValue(role) }, cancellationToken: cancellationToken);
            var link = DatasetCommands.Text(invitation, "link");
            context.Output.Result(invitation, $"Invited {DatasetCommands.Text(invitation, "email")} as {DatasetCommands.Text(invitation, "role")}{(link is null ? "; an email is on its way." : $". No email is sent by this deployment: pass them the link {link}")}");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Remove(CliEnvironment environment)
    {
        var member = new Argument<string>("member") { Description = "The member's user id or address." };
        var yes = new Option<bool>("--yes", "-y") { Description = "Remove without asking; needed when no one is at the terminal." };
        var command = new Command("remove", "Remove a member from the workspace; what they made stays.") { member, yes };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            using var api = new DatasetCommands.Api(context.Connect(profile));
            var id = await CurrentAsync(api.Client, profile, cancellationToken);
            var user = await api.IdOfAsync($"api/v1/workspaces/{id}/members", context.Parsed.GetValue(member)!, "member", "prism-rag workspace members list", cancellationToken, nameProperty: "email", idProperty: "userId");
            if (!context.Parsed.GetValue(yes))
            {
                if (!context.Environment.Interactive)
                {
                    throw new CliException("Pass --yes to remove the member without a prompt.", CliExitCodes.Usage);
                }

                if (!context.Output.Confirm($"Remove {context.Parsed.GetValue(member)} from the workspace?"))
                {
                    context.Output.Message("Nobody was removed.");
                    return CliExitCodes.Success;
                }
            }

            await api.SendAsync(HttpMethod.Delete, $"api/v1/workspaces/{id}/members/{user}", cancellationToken: cancellationToken);
            context.Output.Result(new { workspace = id, userId = user, removed = true }, $"Removed {context.Parsed.GetValue(member)} from the workspace.");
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
                throw new CliException($"You are not a member of a workspace '{wanted}'. See yours with: prism-rag workspace list{context.ProfileArgument}");
            }

            profile.Workspace = chosen.IsPersonal == true ? null : chosen.Id;
            context.Save();
            context.Output.Result(new { id = chosen.Id, name = chosen.Name }, $"Commands now act in {chosen.Name}.");
            return CliExitCodes.Success;
        }));
        return command;
    }
}
