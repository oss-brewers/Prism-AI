namespace Prism.Studio.Apps;

/// <summary>What an app serves and how it is reached (design 06, section 1).</summary>
public enum AppKind
{
    /// <summary>A page: an agent, a team or a conversational flow.</summary>
    Chat,

    /// <summary>HTTP with a key: any design.</summary>
    Api,

    /// <summary>A cron expression: a flow or an agent in task mode.</summary>
    Schedule,

    /// <summary>A call from another system: a flow or an agent.</summary>
    Webhook,

    /// <summary>A messaging platform: an agent or a conversational flow.</summary>
    Channel,

    /// <summary>A search page: a context layer.</summary>
    Search,

    /// <summary>Reserved for the Agent-to-Agent protocol, which version 1.0 does not build (T9.5): the schema takes it and the API refuses it.</summary>
    A2a,

    /// <summary>Reserved for the AG-UI protocol, which version 1.0 does not build (T9.5): the schema takes it and the API refuses it.</summary>
    Agui,
}

/// <summary>Who may use an app (design 06, section 8).</summary>
public enum AppAccess
{
    /// <summary>The workspace's members.</summary>
    Members,

    /// <summary>Named people and groups.</summary>
    Named,

    /// <summary>Anyone with the link.</summary>
    Link,

    /// <summary>A caller with a key.</summary>
    Key,
}

/// <summary>The kinds of design (L02, section 4).</summary>
public enum DesignKind
{
    /// <summary>One agent.</summary>
    Agent,

    /// <summary>A team of agents.</summary>
    Team,

    /// <summary>A flow.</summary>
    Flow,

    /// <summary>A context layer.</summary>
    Context,
}

/// <summary>Why a run is being made.</summary>
public enum RunMode
{
    /// <summary>A run of the live version.</summary>
    Live,

    /// <summary>A builder's test.</summary>
    Test,

    /// <summary>A run of an evaluation set.</summary>
    Evaluation,
}

/// <summary>What started a run.</summary>
public enum RunTrigger
{
    /// <summary>A chat page.</summary>
    Chat,

    /// <summary>An API call.</summary>
    Api,

    /// <summary>A schedule.</summary>
    Schedule,

    /// <summary>A webhook.</summary>
    Webhook,

    /// <summary>A domain event an app of a flow subscribes to (T9.4).</summary>
    Event,

    /// <summary>A channel.</summary>
    Channel,

    /// <summary>The editor.</summary>
    Editor,

    /// <summary>An evaluation.</summary>
    Evaluation,
}

/// <summary>The component that runs a run.</summary>
public enum RunComponent
{
    /// <summary>Prism-Agents.</summary>
    Agents,

    /// <summary>Prism AI Workflow.</summary>
    Workflow,
}

/// <summary>Which kinds of design each kind of app serves (design 06, section 1).</summary>
public static class AppKinds
{
    /// <summary>Whether a kind of app serves a kind of design.</summary>
    public static bool Serves(AppKind app, DesignKind design) => app switch
    {
        AppKind.Chat => design is DesignKind.Agent or DesignKind.Team or DesignKind.Flow,
        AppKind.Api => true,
        AppKind.Schedule or AppKind.Webhook => design is DesignKind.Agent or DesignKind.Flow,
        AppKind.Channel => design is DesignKind.Agent or DesignKind.Flow,
        AppKind.Search => design is DesignKind.Context,
        _ => false,
    };

    /// <summary>Whether a kind is reserved for a protocol version 1.0 does not build: <c>a2a</c> and <c>agui</c> (T9.5).</summary>
    public static bool Reserved(AppKind app) => app is AppKind.A2a or AppKind.Agui;

    /// <summary>The name a kind has in the store and on the wire.</summary>
    public static string Name<T>(T value)
        where T : struct, Enum => value.ToString().ToLowerInvariant();

    /// <summary>A kind by its name.</summary>
    public static T Parse<T>(string name)
        where T : struct, Enum => Enum.Parse<T>(name, ignoreCase: true);
}
