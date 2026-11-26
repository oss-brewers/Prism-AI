using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using PrismRag.Infrastructure.Api;

namespace PrismRag.Api;

/// <summary>
/// The API description's additions (FR-API-006): the security schemes, the problem document, the paging parameters
/// and the list of every stable error code the API answers with.
/// </summary>
internal sealed class PrismRagOpenApiTransformer : IOpenApiDocumentTransformer
{
    /// <summary>The name of the cookie scheme.</summary>
    public const string SessionScheme = "session";

    /// <summary>The name of the bearer scheme of API keys.</summary>
    public const string ApiKeyScheme = "apiKey";

    /// <inheritdoc />
    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.Info.Title = "Prism-RAG API";
        document.Info.Description = "The management and inference API of Prism-RAG. Errors are RFC 9457 problem documents with a stable code.";
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[SessionScheme] = new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Cookie, Name = "prismrag_session", Description = "The session cookie of a signed-in browser; state-changing requests also carry X-CSRF-TOKEN." };
        document.Components.SecuritySchemes[ApiKeyScheme] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", Description = "An API key, prismrag_<prefix>_<secret>." };
        document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>();
        document.Components.Schemas["Problem"] = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Description = "An RFC 9457 problem document.",
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["type"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["title"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["status"] = new OpenApiSchema { Type = JsonSchemaType.Integer },
                ["detail"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["code"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "The stable code of the error; see x-error-codes." },
                ["traceId"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["errors"] = new OpenApiSchema { Type = JsonSchemaType.Object, Description = "The messages by field, for a validation error." },
            },
        };
        document.Extensions ??= new Dictionary<string, IOpenApiExtension>();
        document.Extensions["x-error-codes"] = new JsonNodeExtension(new System.Text.Json.Nodes.JsonArray([.. ErrorCodeCatalog.All().Select(code => (System.Text.Json.Nodes.JsonNode?)code)]));
        return Task.CompletedTask;
    }
}
