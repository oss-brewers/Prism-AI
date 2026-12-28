using PrismRag.SharedKernel.Ids;

namespace PrismRag.Testing.Infrastructure;

/// <summary>Subjects for tests: what an identity provider's tokens would name a user by, as Prism-RAG records owners and actors.</summary>
public static class TestSubjects
{
    /// <summary>A new subject, unique to the test run.</summary>
    public static string New() => "user-" + IdFactory.System.NewGuid().ToString("N");
}
