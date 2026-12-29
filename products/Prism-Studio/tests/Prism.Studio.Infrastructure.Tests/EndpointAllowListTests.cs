using Prism.Studio.Infrastructure.Http;

namespace Prism.Studio.Infrastructure.Tests;

/// <summary>T10.1: the operator's list of the addresses a context binding may name: the same scheme, host and port as an entry, at or under its path.</summary>
public sealed class EndpointAllowListTests
{
    private static readonly string[] Allowed = ["https://rag.internal.example/", "http://rag-dev.local:5080/tenants/acme"];

    [Theory]
    [InlineData("https://rag.internal.example/", true)]
    [InlineData("https://rag.internal.example/rag/", true)]
    [InlineData("https://RAG.internal.example/", true)]
    [InlineData("http://rag-dev.local:5080/tenants/acme", true)]
    [InlineData("http://rag-dev.local:5080/tenants/acme/v1", true)]
    [InlineData("http://rag-dev.local:5080/tenants/acmeco", false)]
    [InlineData("http://rag-dev.local:5080/", false)]
    [InlineData("http://rag.internal.example/", false)]
    [InlineData("https://rag.internal.example:8443/", false)]
    [InlineData("https://rag.internal.example.evil.example/", false)]
    [InlineData("https://user:pw@rag.internal.example/", false)]
    [InlineData("https://rag.internal.example/?x=1", false)]
    [InlineData("ftp://rag.internal.example/", false)]
    public void An_address_is_allowed_only_at_or_under_an_entry(string address, bool allowed) =>
        EndpointAllowList.IsAllowed(new Uri(address), Allowed).Should().Be(allowed);

    [Fact]
    public void An_empty_or_missing_list_allows_nothing()
    {
        EndpointAllowList.IsAllowed(new Uri("https://rag.internal.example/"), []).Should().BeFalse();
        EndpointAllowList.IsAllowed(new Uri("https://rag.internal.example/"), null).Should().BeFalse();
        EndpointAllowList.IsAllowed(null, Allowed).Should().BeFalse();
        EndpointAllowList.IsAllowed(new Uri("https://rag.internal.example/"), ["not an address", "/relative"]).Should().BeFalse();
    }
}
