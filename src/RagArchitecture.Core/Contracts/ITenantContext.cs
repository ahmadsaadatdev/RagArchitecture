using RagArchitecture.Core.Exceptions;
using RagArchitecture.Core.Tenancy;

namespace RagArchitecture.Core.Contracts;

/// <summary>
/// The tenant of the current request, resolved server-side by the tenant middleware.
/// </summary>
public interface ITenantContext
{
    bool IsResolved { get; }

    string TenantId { get; }

    string TenantName { get; }

    void Resolve(TenantDefinition tenant);
}

public sealed class TenantContext : ITenantContext
{
    private TenantDefinition? _tenant;

    public bool IsResolved => _tenant is not null;

    public string TenantId => _tenant?.TenantId ?? throw new TenantNotResolvedException();

    public string TenantName => _tenant?.DisplayName ?? throw new TenantNotResolvedException();

    public void Resolve(TenantDefinition tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        if (string.IsNullOrWhiteSpace(tenant.TenantId))
        {
            throw new ArgumentException("TenantId must be provided by the server-side tenant registry.", nameof(tenant));
        }

        _tenant = tenant;
    }
}
