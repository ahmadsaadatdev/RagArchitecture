using System.Security.Cryptography;
using System.Text;

namespace RagArchitecture.Core.Tenancy;

/// <summary>
/// A tenant registered on the server. API keys are server-side credentials mapped to a single tenant.
/// </summary>
public sealed class TenantDefinition
{
    public string TenantId { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string ApiKey { get; set; } = string.Empty;
}

/// <summary>
/// Server-side tenant registry bound from configuration ("Tenants" section).
/// </summary>
public sealed class TenantsOptions
{
    public const string SectionName = "Tenants";

    public List<TenantDefinition> Items { get; set; } = [];
}

/// <summary>
/// Resolves API keys to tenants. Only the server knows this mapping.
/// </summary>
public interface ITenantRegistry
{
    TenantDefinition? ResolveByApiKey(string? apiKey);

    IReadOnlyList<TenantDefinition> GetAll();
}

public sealed class TenantRegistry : ITenantRegistry
{
    private readonly TenantsOptions _options;

    public TenantRegistry(Microsoft.Extensions.Options.IOptions<TenantsOptions> options)
    {
        _options = options.Value;
    }

    public TenantDefinition? ResolveByApiKey(string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return null;
        }

        // Compare every configured key in constant time so response timing does not leak key prefixes
        // (matching SecurityMiddleware's claim verification).
        TenantDefinition? match = null;
        foreach (var tenant in _options.Items)
        {
            if (string.IsNullOrEmpty(tenant.ApiKey))
            {
                continue;
            }

            if (FixedTimeEquals(tenant.ApiKey, apiKey) && match is null)
            {
                match = tenant;
            }
        }

        return match;
    }

    public IReadOnlyList<TenantDefinition> GetAll() => _options.Items;

    private static bool FixedTimeEquals(string expected, string provided)
    {
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var providedBytes = Encoding.UTF8.GetBytes(provided);
        return expectedBytes.Length == providedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }
}
