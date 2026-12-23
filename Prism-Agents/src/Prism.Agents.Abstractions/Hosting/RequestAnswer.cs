using System.Text.Json;

namespace Prism.Agents.Hosting;

/// <summary>The answer to a pending request, as the run host hands it to the step it resumes (design 08, section 1).</summary>
/// <param name="RequestId">The request answered.</param>
/// <param name="Approval">The decision, for an approval.</param>
/// <param name="Input">The answer, for a question.</param>
/// <param name="AnsweredBy">Who answered.</param>
/// <param name="AnsweredAt">When.</param>
public sealed record RequestAnswer(string RequestId, ApprovalOutcome? Approval, JsonElement? Input, string AnsweredBy, DateTimeOffset AnsweredAt);
