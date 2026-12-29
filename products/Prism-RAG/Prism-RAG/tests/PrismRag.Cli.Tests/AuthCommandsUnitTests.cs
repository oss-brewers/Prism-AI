using System.Text.Json;

namespace PrismRag.Cli.Tests;

/// <summary><c>auth login</c> and <c>auth status</c> against a scripted deployment: the kind of credential a profile keeps.</summary>
[Trait("Category", "Unit")]
public sealed class AuthCommandsUnitTests
{
    [Theory]
    [InlineData("prk_abcdefghijkl_0123456789012345678901234567890123456789012", "api key")]
    [InlineData("prismrag_abcdefgh_0123456789012345678901234567890123456789012", "api key")]
    [InlineData("eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiJkYW5hIn0.c2lnbmF0dXJl", "access token")]
    public async Task A_key_of_either_form__is_an_api_key__and_anything_else_an_access_token(string credential, string kind)
    {
        using var deployment = new ScriptedDeployment();
        using var cli = new CliRunner(() => deployment);

        var login = await cli.RunAsync($"auth login --server {ScriptedDeployment.Server} --api-key-stdin -o json", credential);
        var status = await cli.RunAsync("auth status -o json");

        login.ExitCode.Should().Be(0, login.Error);
        status.ExitCode.Should().Be(0, status.Error);
        JsonElement.Parse(status.Output).GetProperty("credential").GetString().Should().Be(kind);
    }
}
