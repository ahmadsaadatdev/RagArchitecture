using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using RagArchitecture.Core.Tenancy;

namespace RagArchitecture.Api.Startup;

/// <summary>
/// Fails fast outside Development/Testing when API keys or storage credentials are missing,
/// so the API never starts silently without authentication or with unusable secrets.
/// Secrets belong in environment variables, User-Secrets (Development) or a secret manager,
/// not in appsettings.json.
/// </summary>
internal static class StartupSecretValidator
{
    public static void Validate(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
        {
            return;
        }

        var problems = new List<string>();

        if (string.IsNullOrWhiteSpace(configuration["Admin:ApiKey"]))
        {
            problems.Add("Admin:ApiKey is required.");
        }

        var tenants = configuration
            .GetSection($"{TenantsOptions.SectionName}:Items")
            .Get<List<TenantDefinition>>() ?? [];
        if (tenants.Count == 0)
        {
            problems.Add("Tenants:Items must configure at least one tenant.");
        }
        else
        {
            if (tenants.Any(t => string.IsNullOrWhiteSpace(t.TenantId) || string.IsNullOrWhiteSpace(t.ApiKey)))
            {
                problems.Add("Every tenant in Tenants:Items requires a non-empty TenantId and ApiKey.");
            }

            if (tenants
                .Where(t => !string.IsNullOrWhiteSpace(t.TenantId))
                .GroupBy(t => t.TenantId, StringComparer.OrdinalIgnoreCase)
                .Any(g => g.Count() > 1))
            {
                problems.Add("TenantId values in Tenants:Items must be unique.");
            }
        }

        if (string.Equals(configuration["AI:Provider"], "OpenAI", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(configuration["AI:ApiKey"]))
        {
            problems.Add("AI:ApiKey is required when AI:Provider is 'OpenAI'.");
        }

        if (string.Equals(configuration["Storage:GraphStore"] ?? "Neo4j", "Neo4j", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(configuration["Storage:Neo4jPassword"]))
        {
            problems.Add("Storage:Neo4jPassword is required when Storage:GraphStore is 'Neo4j'.");
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                $"Configuration for environment '{environment.EnvironmentName}' is incomplete. " +
                string.Join(" ", problems) +
                " Supply secrets via environment variables, User-Secrets (Development) or a secret manager.");
        }
    }
}
