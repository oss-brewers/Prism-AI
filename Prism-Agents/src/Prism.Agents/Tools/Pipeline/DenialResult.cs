namespace Prism.Agents.Tools.Pipeline;

/// <summary>What the model reads for a call that screening did not let run (design 06, sections 3 and 4.1): what was wrong, with the code of
/// the catalogue, and no internal detail and no policy text. The text is the call's reason in the journal, so that a replayed call returns what
/// the first gave the model, and the code can be read back from it.</summary>
internal static class DenialResult
{
    /// <summary>The text of a denial: <c>&lt;code&gt;: &lt;reason&gt;</c>.</summary>
    /// <param name="code">The code.</param>
    /// <param name="reason">What the model is told.</param>
    /// <returns>The text.</returns>
    public static string Text(string code, string reason) => $"{code}: {reason}";

    /// <summary>The text of a denial.</summary>
    /// <param name="verdict">The verdict.</param>
    /// <returns>The text.</returns>
    public static string Text(ToolVerdict.Deny verdict)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        return Text(verdict.Code, verdict.Reason);
    }

    /// <summary>The text of arguments that do not match the schema: each fault on a line of its own, so that the model can correct them in its
    /// next step.</summary>
    /// <param name="tool">The tool.</param>
    /// <param name="errors">The faults.</param>
    /// <returns>The text.</returns>
    public static string Text(string tool, IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        return Text(AgentErrorCodes.ToolArgumentsInvalid, $"The arguments are not valid for the tool '{tool}':{string.Concat(errors.Select(e => "\n- " + e))}");
    }

    /// <summary>The code of a denial's text, where it has one of the catalogue.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The code, or null.</returns>
    public static string? CodeOf(string? text)
    {
        var colon = text?.IndexOf(": ", StringComparison.Ordinal) ?? -1;
        return colon > 0 && AgentErrorCatalogue.TryGet(text![..colon], out _) ? text[..colon] : null;
    }

    /// <summary>The denial of a tool that the agent does not have: the model is told it does not exist (SEC-2).</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>The verdict.</returns>
    public static ToolVerdict.Deny Unknown(string tool) => new(AgentErrorCodes.ToolNotAvailable, $"The tool '{tool}' does not exist.");

    /// <summary>The denial of a tool that the step did not offer (design 06, section 6).</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>The verdict.</returns>
    public static ToolVerdict.Deny NotOffered(string tool) => new(AgentErrorCodes.ToolNotAvailable, $"The tool '{tool}' is not available in this step.");

    /// <summary>The denial of a call that the deployment's or the tenant's tool policy forbids.</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>The verdict.</returns>
    public static ToolVerdict.Deny NotPermitted(string tool) => new(AgentErrorCodes.PolicyDenied, $"A call of the tool '{tool}' is not permitted.");

    /// <summary>The denial of a call from an origin that may not call the tool (design 06, section 11; WP-2.10).</summary>
    /// <param name="tool">The tool.</param>
    /// <param name="origin">The call's origin.</param>
    /// <returns>The verdict.</returns>
    public static ToolVerdict.Deny NotFromOrigin(string tool, Storage.ToolCallOrigin origin) =>
        new(AgentErrorCodes.PolicyDenied, $"A call of the tool '{tool}' from {origin.ToString().ToLowerInvariant()} code is not permitted.");

    /// <summary>The denial of a call that a stage could not check (SEC-9): the stage is named, and nothing of why.</summary>
    /// <param name="stage">The stage.</param>
    /// <param name="tool">The tool.</param>
    /// <param name="timedOut">Whether the stage did not answer in time, rather than failed.</param>
    /// <returns>The verdict.</returns>
    public static ToolVerdict.Deny Unavailable(IToolScreeningStage stage, string tool, bool timedOut)
    {
        ArgumentNullException.ThrowIfNull(stage);
        return new(stage.FailureCode, $"The call of '{tool}' could not be checked ({stage.Name} {(timedOut ? "did not answer in time" : "failed")}), and it did not run.");
    }
}
