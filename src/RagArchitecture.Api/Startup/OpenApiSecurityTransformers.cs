using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace RagArchitecture.Api.Startup;

/// <summary>
/// Documents the API-key headers enforced by <c>SecurityMiddleware</c> so Swagger UI
/// shows an Authorize button for tenant and admin endpoints.
/// </summary>
internal sealed class ApiKeySecurityDocumentTransformer : IOpenApiDocumentTransformer
{
    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["ApiKey"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-Api-Key",
            Description = "Tenant API key (for example acme-demo-key or globex-demo-key)."
        };
        document.Components.SecuritySchemes["AdminKey"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-Admin-Key",
            Description = "Admin API key for the reindex and evaluation endpoints."
        };
        return Task.CompletedTask;
    }
}

internal sealed class ApiKeySecurityOperationTransformer : IOpenApiOperationTransformer
{
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        var path = "/" + (context.Description.RelativePath ?? string.Empty).TrimStart('/');
        var scheme = path.StartsWith("/api/rag", StringComparison.OrdinalIgnoreCase)
            ? "ApiKey"
            : path.StartsWith("/api/admin", StringComparison.OrdinalIgnoreCase) ||
              path.StartsWith("/api/evaluation", StringComparison.OrdinalIgnoreCase)
                ? "AdminKey"
                : null;

        if (scheme is not null)
        {
            operation.Security =
            [
                new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference(scheme, context.Document)] = []
                }
            ];
        }

        return Task.CompletedTask;
    }
}
