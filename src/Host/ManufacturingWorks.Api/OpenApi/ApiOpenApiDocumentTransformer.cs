using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace ManufacturingWorks.Api;

internal sealed class ApiOpenApiDocumentTransformer : IOpenApiDocumentTransformer
{
    public Task TransformAsync(
        OpenApiDocument document,
        OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        document.Info = new OpenApiInfo
        {
            Title = "ManufacturingWorks API",
            Version = "1.0.0",
            Summary = "Multi-tenant manufacturing ERP contract.",
            Description =
                "HTTP contract for ManufacturingWorks. Behavior rules are in `SRS.md` and `spec/`.\n\n"
                + "Paths include the `/api/v1` prefix. Bodies are JSON and rejections use `application/problem+json` "
                + "with `code` and optional `fields`. Tenant identity comes from the session. "
                + "`Idempotency-Key` is required on POST operations that create a stock or financial effect. "
                + "Versioned aggregates return `version` and require `If-Match` on mutation. "
                + "Collections use cursor pagination with a maximum `limit` of 200.",
            License = new OpenApiLicense
            {
                Name = "Proprietary",
                Identifier = "LicenseRef-Proprietary"
            }
        };

        document.Servers = new List<OpenApiServer>
        {
            new()
            {
                Url = "/",
                Description = "Current host"
            }
        };

        document.Tags = new HashSet<OpenApiTag>(
            ApiOpenApi.TagDescriptions.Select(tag => new OpenApiTag
            {
                Name = tag.Key,
                Description = tag.Value
            }));

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[ApiOpenApi.AuthScheme] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "Session-issued JWT access token."
        };

        document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>();
        document.Components.Schemas[ApiOpenApi.ProblemSchemaId] = CreateProblemSchema();

        var problemResponse = new OpenApiResponse
        {
            Description = "Rejection or unexpected failure with an error code and optional fields.",
            Content = new Dictionary<string, OpenApiMediaType>
            {
                ["application/problem+json"] = new OpenApiMediaType
                {
                    Schema = new OpenApiSchemaReference(ApiOpenApi.ProblemSchemaId, document)
                }
            }
        };

        document.Components.Responses ??= new Dictionary<string, IOpenApiResponse>();
        document.Components.Responses[ApiOpenApi.ProblemResponseId] = problemResponse;

        return Task.CompletedTask;
    }

    private static OpenApiSchema CreateProblemSchema() =>
        new()
        {
            Type = JsonSchemaType.Object,
            AdditionalPropertiesAllowed = false,
            Required = new HashSet<string> { "type", "title", "status", "code" },
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["type"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri" },
                ["title"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["status"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "400", Maximum = "599" },
                ["detail"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["instance"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" },
                ["code"] = new OpenApiSchema { Type = JsonSchemaType.String, Pattern = "^[A-Z][A-Z0-9_]+$" },
                ["fields"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    Description = "Validation or conflict details keyed by field name.",
                    AdditionalProperties = new OpenApiSchema { Type = JsonSchemaType.String }
                },
                ["traceId"] = new OpenApiSchema { Type = JsonSchemaType.String }
            }
        };
}
