using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using PrismRag.Infrastructure.Api;

namespace PrismRag.Server;

/// <summary>
/// The API description's additions (FR-API-006): the security schemes, the problem document, the paging parameters
/// and the list of every stable error code the API answers with.
/// </summary>
internal sealed class PrismRagOpenApiTransformer : IOpenApiDocumentTransformer
{
    /// <summary>The name of the bearer scheme of access tokens.</summary>
    public const string AccessTokenScheme = "accessToken";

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
        document.Components.SecuritySchemes[AccessTokenScheme] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT", Description = "An access token of an issuer the deployment trusts (Prism:Rag:Access:Issuers), which names the tenant, the subject, the groups and the permissions (rag.<resource>.<action>), or roles the deployment maps to them." };
        document.Components.SecuritySchemes[ApiKeyScheme] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", Description = "An API key, prk_<prefix>_<secret>; one of the older form prismrag_<prefix>_<secret> is still accepted." };
        document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>();
        document.Components.Schemas["Problem"] = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Description = "An RFC 9457 problem document.",
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["type"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["title"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["status"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32" },
                ["detail"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["instance"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["code"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "The stable code of the error; see x-error-codes." },
                ["traceId"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["retryable"] = new OpenApiSchema { Type = JsonSchemaType.Boolean, Description = "Whether the same request may succeed later." },
                ["errors"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    Description = "The messages by field, for a validation error.",
                    AdditionalProperties = new OpenApiSchema { Type = JsonSchemaType.Array, Items = new OpenApiSchema { Type = JsonSchemaType.String } },
                },
            },
        };
        UseProblemForErrorResponses(document);
        document.Extensions ??= new Dictionary<string, IOpenApiExtension>();
        document.Extensions["x-error-codes"] = new JsonNodeExtension(new System.Text.Json.Nodes.JsonArray([.. ErrorCodeCatalog.Of(typeof(PrismRagOpenApiTransformer).Assembly).Select(code => (System.Text.Json.Nodes.JsonNode?)code)]));
        UseOneLineEnding(document);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Writes every description and summary with line feeds. They come from the XML documentation, which the compiler
    /// writes with the line endings of the platform it runs on, and the committed description must be the same on each.
    /// </summary>
    private static void UseOneLineEnding(OpenApiDocument document)
    {
        static string? Normalised(string? text) => text?.ReplaceLineEndings("\n");

        var visited = new HashSet<OpenApiSchema>(ReferenceEqualityComparer.Instance);
        void Schema(IOpenApiSchema? candidate)
        {
            // A reference carries a description of its own, such as that of a nullable property (oneOf null and $ref).
            if (candidate is OpenApiSchemaReference reference)
            {
                // Only a description that holds a carriage return is set: setting one moves it after the $ref.
                if (reference.Description is { } own && own.Contains('\r', StringComparison.Ordinal))
                {
                    reference.Description = Normalised(own);
                }

                return;
            }

            if (candidate is not OpenApiSchema schema || !visited.Add(schema))
            {
                return;
            }

            schema.Description = Normalised(schema.Description);
            foreach (var property in schema.Properties?.Values ?? [])
            {
                Schema(property);
            }

            Schema(schema.Items);
            Schema(schema.AdditionalProperties);
            foreach (var part in (schema.AllOf ?? []).Concat(schema.AnyOf ?? []).Concat(schema.OneOf ?? []))
            {
                Schema(part);
            }
        }

        foreach (var schema in document.Components?.Schemas?.Values ?? [])
        {
            Schema(schema);
        }

        foreach (var operation in (document.Paths ?? []).SelectMany(path => path.Value.Operations ?? []).Select(operation => operation.Value))
        {
            operation.Summary = Normalised(operation.Summary);
            operation.Description = Normalised(operation.Description);
            foreach (var parameter in (operation.Parameters ?? []).OfType<OpenApiParameter>())
            {
                parameter.Description = Normalised(parameter.Description);
                Schema(parameter.Schema);
            }

            foreach (var response in (operation.Responses ?? []).Select(response => response.Value).OfType<OpenApiResponse>())
            {
                response.Description = Normalised(response.Description);
                foreach (var media in response.Content?.Values ?? [])
                {
                    Schema(media.Schema);
                }
            }

            if (operation.RequestBody is OpenApiRequestBody body)
            {
                body.Description = Normalised(body.Description);
                foreach (var media in body.Content?.Values ?? [])
                {
                    Schema(media.Schema);
                }
            }
        }
    }

    /// <summary>
    /// Points every problem response at <c>Problem</c>. The framework describes them with its own problem schema, which
    /// has no stable code, field errors or trace id, so generated clients would drop exactly what a caller acts on.
    /// </summary>
    private static void UseProblemForErrorResponses(OpenApiDocument document)
    {
        var problem = new OpenApiSchemaReference("Problem", document);
        var responses = (document.Paths ?? [])
            .SelectMany(path => path.Value.Operations ?? [])
            .SelectMany(operation => operation.Value.Responses ?? [])
            .Select(response => response.Value);
        foreach (var response in responses)
        {
            foreach (var media in (response.Content ?? new Dictionary<string, IOpenApiMediaType>()).Where(media => media.Key == "application/problem+json"))
            {
                if (media.Value is OpenApiMediaType editable)
                {
                    editable.Schema = problem;
                }
            }
        }

        foreach (var replaced in new[] { "ProblemDetails", "HttpValidationProblemDetails" })
        {
            document.Components!.Schemas!.Remove(replaced);
        }
    }
}

/// <summary>Describes the strongly typed ids as the strings they are written as, such as <c>usr_</c> followed by 32 hexadecimal digits.</summary>
internal sealed class StronglyTypedIdSchemaTransformer : IOpenApiSchemaTransformer
{
    /// <inheritdoc />
    public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(context);
        if (IsStronglyTypedId(context.JsonTypeInfo.Type))
        {
            schema.Type = JsonSchemaType.String;
            schema.Properties?.Clear();
        }

        return Task.CompletedTask;
    }

    /// <summary>Whether a type, or the type a nullable wraps, is a strongly typed id.</summary>
    public static bool IsStronglyTypedId(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return underlying.GetInterfaces().Any(candidate => candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(PrismRag.SharedKernel.Ids.IStronglyTypedId<>));
    }
}
