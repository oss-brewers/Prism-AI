namespace Prism.Agents.Knowledge;

/// <summary>A citation in a run's answer (design 07, section 6.6; CTX-8): a marker <c>[n]</c> the model wrote that names a passage it was given,
/// where the marker is in the answer, the part of the answer it supports, and the passage. Positions count characters of
/// <c>RunResult.Output</c>.</summary>
/// <param name="Number">The number the marker names.</param>
/// <param name="Start">Where the marker starts.</param>
/// <param name="Length">The marker's length.</param>
/// <param name="SpanStart">Where the part it supports starts: the start of its sentence.</param>
/// <param name="SpanLength">The length of the part it supports, up to the marker.</param>
/// <param name="Source">The passage.</param>
public sealed record Citation(int Number, int Start, int Length, int SpanStart, int SpanLength, SourceReference Source);
