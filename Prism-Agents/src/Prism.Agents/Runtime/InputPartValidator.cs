using System.Globalization;
using Microsoft.Extensions.AI;
using Prism.Gateway;

namespace Prism.Agents.Runtime;

/// <summary>Checks the parts of a run's input that go to a model, before the run starts (design 04, sections 4 and 9.2; AGT-11): an image or a
/// file, as <see cref="DataContent"/> or <see cref="UriContent"/>, needs every model of the agent's route to declare that input; the bytes of a
/// part are held in memory for the request that carries them, so a part may not exceed <c>Prism:Agents:Files:MaxModelPartBytes</c>; and its
/// media type must be one the deployment allows (<c>Prism:Agents:Files:AllowedMediaTypes</c>). A <see cref="UriContent"/> is fetched by the
/// provider, not by Prism-Agents, so it is allowed only where the tenant's settings and the deployment both allow it
/// (<c>TenantSettings.AllowUriInput</c>, <c>Prism:Agents:Files:AllowUriInput</c>); otherwise it is <c>policy.not_permitted</c>. A refusal says
/// which part and why.</summary>
/// <remarks>A part above 64 KiB is written to the file store once the checks have passed (<see cref="InputPartFiles"/>).</remarks>
internal static class InputPartValidator
{
    /// <summary>The first problem of an input, or null when every part may go to the models.</summary>
    /// <param name="input">The input messages.</param>
    /// <param name="route">The models the run could be answered from; null when Prism Gateway's catalogue is not registered, and the gateway
    /// checks the capability at the call.</param>
    /// <param name="files">The deployment's limits of files.</param>
    /// <param name="agent">The agent's name, for the message.</param>
    /// <param name="allowUri">Whether a part by reference is allowed: the tenant's effective setting, on only when the deployment's is too; off when not given.</param>
    /// <returns>The refusal, or null.</returns>
    public static AgentError? Check(IEnumerable<ChatMessage> input, IReadOnlyList<ModelDescriptor>? route, FilesOptions files, string agent, bool allowUri = false)
    {
        var index = 0;
        foreach (var part in input.SelectMany(m => m.Contents))
        {
            index++;
            var (mediaType, size) = part switch
            {
                DataContent data => (data.MediaType, (long?)data.Data.Length),
                UriContent uri => (uri.MediaType, null),
                _ => ((string?)null, (long?)null),
            };
            if (mediaType is null)
            {
                continue;
            }

            if (size is { } bytes && bytes > files.MaxModelPartBytes)
            {
                return AgentErrorCatalogue.Create(AgentErrorCodes.FileLimitExceeded, string.Create(CultureInfo.InvariantCulture,
                    $"Part {index} of the input ({mediaType}) is {bytes} bytes, above the {files.MaxModelPartBytes} bytes a part that goes to a model may have (Prism:Agents:Files:MaxModelPartBytes)."));
            }

            if (!files.Allows(mediaType))
            {
                return AgentErrorCatalogue.Create(AgentErrorCodes.FileMediaTypeNotAllowed,
                    $"Part {index} of the input has the media type {mediaType}, which the deployment does not allow (Prism:Agents:Files:AllowedMediaTypes).");
            }

            var needs = Needs(part);
            if (needs != ModelCapabilities.None && route?.FirstOrDefault(m => !m.Has(needs)) is { } blind)
            {
                return AgentErrorCatalogue.Create(AgentErrorCodes.ModelCapabilityMissing, needs == ModelCapabilities.ImageInput
                    ? $"The input has an image, and the model {blind.Reference} of the agent '{agent}' does not accept images."
                    : $"The input has a file ({mediaType}), and the model {blind.Reference} of the agent '{agent}' does not accept files.");
            }

            if (part is UriContent && !allowUri)
            {
                return AgentErrorCatalogue.Create(AgentErrorCodes.PolicyNotPermitted,
                    $"Part {index} of the input is a reference to {mediaType} content, which the provider would fetch; the tenant's settings do not allow input by reference (TenantSettings.AllowUriInput, and Prism:Agents:Files:AllowUriInput for the deployment). Send the content itself.");
            }
        }

        return null;
    }

    // An image needs image input, and any other part file input, as the gateway reads a request (StepModelClientFactory.RequirementsOf).
    private static ModelCapabilities Needs(AIContent part) => part switch
    {
        DataContent data when data.HasTopLevelMediaType("image") => ModelCapabilities.ImageInput,
        UriContent uri when uri.HasTopLevelMediaType("image") => ModelCapabilities.ImageInput,
        _ => ModelCapabilities.FileInput,
    };
}
