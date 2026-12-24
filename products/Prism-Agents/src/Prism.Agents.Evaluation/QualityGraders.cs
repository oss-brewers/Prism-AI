using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;

namespace Prism.Agents.Evaluation;

/// <summary>The model-graded evaluators an evaluation set may name in its file (design 13, section 7): the quality evaluators of
/// <c>Microsoft.Extensions.AI.Evaluation.Quality</c> that judge an answer from the conversation alone. Each needs a judging model, which the runner
/// reaches through Prism Gateway (<see cref="EvaluationRunner.WithJudge(string)"/>). Code may give any other evaluator of the library directly.</summary>
public static class QualityGraders
{
    private static readonly Dictionary<string, Func<IEvaluator>> Graders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["relevance"] = () => new RelevanceEvaluator(),
        ["coherence"] = () => new CoherenceEvaluator(),
        ["fluency"] = () => new FluencyEvaluator(),
    };

    /// <summary>The names a set may use.</summary>
    public static IReadOnlyList<string> Names { get; } = [.. Graders.Keys.Order(StringComparer.Ordinal)];

    /// <summary>Whether a name is one of <see cref="Names"/>.</summary>
    /// <param name="name">The name.</param>
    /// <returns>Whether it is known.</returns>
    public static bool IsKnown(string name) => name is not null && Graders.ContainsKey(name);

    /// <summary>Creates the evaluator of a name.</summary>
    /// <param name="name">One of <see cref="Names"/>.</param>
    /// <returns>The evaluator.</returns>
    /// <exception cref="ArgumentException">The name is not known.</exception>
    public static IEvaluator Create(string name) =>
        name is not null && Graders.TryGetValue(name, out var create)
            ? create()
            : throw new ArgumentException($"'{name}' is not a grader; the graders are {string.Join(", ", Names)}.", nameof(name));
}
