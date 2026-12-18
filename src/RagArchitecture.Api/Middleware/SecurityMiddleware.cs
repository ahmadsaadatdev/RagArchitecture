using System.Security.Cryptography;
using System.Text;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Tenancy;

namespace RagArchitecture.Api.Middleware;

/// <summary>
/// Enforces server-side authentication and tenancy:
///  - /api/rag/**        requires X-Api-Key mapped to a tenant by the server-side tenant registry;
///                       the resolved tenant is placed in ITenantContext (never accepted from the body).
///  - /api/admin/**, /api/evaluation/** require X-Admin-Key.
/// </summary>
public sealed class SecurityMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ITenantRegistry _tenantRegistry;
    private readonly string? _adminApiKey;

    public SecurityMiddleware(RequestDelegate next, ITenantRegistry tenantRegistry, IConfiguration configuration)
    {
        _next = next;
        _tenantRegistry = tenantRegistry;
        _adminApiKey = configuration["Admin:ApiKey"];
    }

    public async Task InvokeAsync(HttpContext context, ITenantContext tenantContext)
    {
        var path = context.Request.Path;

        if (path.StartsWithSegments("/api/admin", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWithSegments("/api/evaluation", StringComparison.OrdinalIgnoreCase))
        {
            var provided = context.Request.Headers["X-Admin-Key"].ToString();
            if (string.IsNullOrEmpty(_adminApiKey) || !FixedTimeEquals(provided, _adminApiKey))
            {
                await WriteUnauthorizedAsync(context, "Missing or invalid X-Admin-Key header.").ConfigureAwait(false);
                return;
            }

            await _next(context).ConfigureAwait(false);
            return;
        }

        if (path.StartsWithSegments("/api/rag", StringComparison.OrdinalIgnoreCase))
        {
            var apiKey = context.Request.Headers["X-Api-Key"].ToString();
            var tenant = _tenantRegistry.ResolveByApiKey(apiKey);
            if (tenant is null)
            {
                await WriteUnauthorizedAsync(context, "Missing or invalid X-Api-Key header.").ConfigureAwait(false);
                return;
            }

            // Tenancy is enforced server-side: the client cannot choose or override the tenant.
            tenantContext.Resolve(tenant);
            context.Response.Headers["X-Resolved-Tenant"] = tenant.TenantId;
            await _next(context).ConfigureAwait(false);
            return;
        }

        await _next(context).ConfigureAwait(false);
    }

    private static bool FixedTimeEquals(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return leftBytes.Length == rightBytes.Length &&
               CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static async Task WriteUnauthorizedAsync(HttpContext context, string message)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new { error = message }).ConfigureAwait(false);
    }
}
