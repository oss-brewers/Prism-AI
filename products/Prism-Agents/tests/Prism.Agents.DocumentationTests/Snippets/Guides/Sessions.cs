using Microsoft.Extensions.AI;
using Prism.Agents.Runs;

namespace Prism.Agents.DocumentationTests.Snippets.Guides;

// The code of docs/guides/sessions.md.
internal static class Sessions
{
    public static async Task ConversationAsync(IAgentRunner runner, CancellationToken ct)
    {
        #region continue
        // The first run starts a new session; its handle names it.
        var first = await runner.StartAsync(new RunRequest
        {
            Agent = "support",
            Input = [new(ChatRole.User, "Where is order 42?")],
            User = new RunPrincipal(new UserId("ann")),
        }, ct);
        await first.WaitAsync(ct);

        // The next run continues it: the model sees the earlier turns.
        var second = await runner.RunAsync(new RunRequest
        {
            Agent = "support",
            Session = first.Session,
            Input = [new(ChatRole.User, "And when will it arrive?")],
            User = new RunPrincipal(new UserId("ann")),
            WhenSessionBusy = SessionBusyBehavior.Queue,
        }, ct);
        #endregion
        _ = second;
    }

    public static SessionId OwnId()
    {
        #region own-id
        // Your own identifier, such as the conversation's id in your application (at most 64 characters).
        SessionId session = SessionId.Parse("chat-7f3a9c");
        #endregion
        return session;
    }
}
