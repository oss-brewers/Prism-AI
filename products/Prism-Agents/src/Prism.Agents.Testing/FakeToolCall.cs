namespace Prism.Agents.Testing;

/// <summary>One call that a <see cref="FakeTool"/> received.</summary>
/// <param name="Arguments">A copy of the arguments.</param>
/// <param name="At">When it was called, on the tool's clock.</param>
public sealed record FakeToolCall(IReadOnlyDictionary<string, object?> Arguments, DateTimeOffset At);
