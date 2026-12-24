using Docker.DotNet;
using Docker.DotNet.Models;

namespace Prism.Agents.Sandbox.Container.Tests;

/// <summary>The machine's container engine, seen from outside the provider, to check what the provider made.</summary>
internal static class Engine
{
    private static readonly Lazy<DockerClient> Shared = new(() => new DockerClientBuilder().WithTimeout(TimeSpan.FromMinutes(2)).Build());

    public static DockerClient Client => Shared.Value;

    public static async Task<bool> ContainerExistsAsync(string id)
    {
        try
        {
            await Client.Containers.InspectContainerAsync(id, CancellationToken.None);
            return true;
        }
        catch (DockerContainerNotFoundException)
        {
            return false;
        }
    }

    public static async Task<bool> VolumeExistsAsync(string name)
    {
        try
        {
            await Client.Volumes.InspectAsync(name, CancellationToken.None);
            return true;
        }
        catch (DockerApiException failure) when (failure.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    public static Task<ContainerInspectResponse> InspectAsync(string id) => Client.Containers.InspectContainerAsync(id, CancellationToken.None);
}
