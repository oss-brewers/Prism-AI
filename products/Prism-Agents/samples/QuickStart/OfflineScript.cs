using Microsoft.Extensions.Configuration;
using Prism.Gateway;

/// <summary>What the scripted model of the quick start answers with no key: a call of the tool, then an answer with what the tool returned.</summary>
internal static class OfflineScript
{
    public static PrismGatewayBuilder UseScriptedModelWhenNoKey(this PrismGatewayBuilder builder, IConfiguration configuration) =>
        builder.UseScriptedModelWhenNoKey(configuration, "claude-sonnet-5-5",
            Offline.Call("weather", new { city = "Pune" }),
            Offline.Answer($"The weather in Pune: {Offline.ToolResult}"));
}
