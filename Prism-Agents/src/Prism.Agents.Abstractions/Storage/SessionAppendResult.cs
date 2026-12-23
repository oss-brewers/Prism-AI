namespace Prism.Agents.Storage;

/// <summary>The result of an append to a session, which is conditional on the session's next sequence (design 02, section 4.3).</summary>
/// <param name="Appended">Whether the messages were appended; false when the expected sequence was not the session's.</param>
/// <param name="NextSeq">The session's next sequence after the call.</param>
public sealed record SessionAppendResult(bool Appended, long NextSeq);
