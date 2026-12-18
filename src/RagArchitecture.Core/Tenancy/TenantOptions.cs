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

        return _options.Items.FirstOrDefault(t =>
            !string.IsNullOrEmpty(t.ApiKey) &&
            string.Equals(t.ApiKey, apiKey, StringComparison.Ordinal));
    }

    public IReadOnlyList<TenantDefinition> GetAll() => _options.Items;
}
