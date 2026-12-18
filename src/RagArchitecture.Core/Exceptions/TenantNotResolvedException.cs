namespace RagArchitecture.Core.Exceptions;

/// <summary>
/// Thrown when a caller tries to access tenant data without a server-resolved tenant.
/// </summary>
public sealed class TenantNotResolvedException()
    : InvalidOperationException("No tenant has been resolved for the current request. The tenant must be resolved server-side before accessing tenant data.");
