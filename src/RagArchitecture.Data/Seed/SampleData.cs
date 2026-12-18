using RagArchitecture.Core.Models;

namespace RagArchitecture.Data.Seed;

/// <summary>
/// Demo knowledge base and operational data. Two tenants (acme, globex) share similar vocabulary
/// (both use Helios Database) so tenant isolation tests are meaningful.
/// </summary>
public static class SampleData
{
    public const string AcmeTenantId = "acme";
    public const string GlobexTenantId = "globex";

    private static readonly DateTimeOffset SeedTimestamp = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    public static IReadOnlyList<KnowledgeDocument> Documents { get; } =
    [
        new(
            "doc-acme-aurora-platform",
            AcmeTenantId,
            "Aurora Cloud Platform Overview",
            "Aurora Cloud provides Helios Database. Helios Database is a managed SQL database for enterprise workloads. Aurora Cloud hosts Helios Database in the EU region. Helios Database encrypts data at rest and supports point-in-time recovery.",
            "handbook/aurora-platform.md",
            SeedTimestamp),
        new(
            "doc-acme-payments-runbook",
            AcmeTenantId,
            "Acme Retail Payments Runbook",
            "Acme Retail uses Helios Database for payments processing. Acme Retail operates in the EU region. Acme Retail processes card payments through the Helios Payments API. Acme Retail connects to Helios Database through the private network. Payment records are retained for seven years in the EU region.",
            "runbooks/payments.md",
            SeedTimestamp),
        new(
            "doc-acme-support-policy",
            AcmeTenantId,
            "Acme Retail Premium Support Policy",
            "Acme Retail Premium Support responds to critical incidents within one hour. Standard requests receive a response within four hours. On-call engineers handle critical incidents around the clock. Acme Retail Premium Support operates in the EU region.",
            "policies/support.md",
            SeedTimestamp),
        new(
            "doc-globex-analytics-platform",
            GlobexTenantId,
            "Globex Analytics Platform",
            "Globex Corp uses Helios Database for analytics workloads. Globex Corp operates in the US region. Globex Corp stores telemetry in Helios Database. Globex Analytics Service reads aggregated sales data every night. Globex Analytics Service depends on Helios Database.",
            "handbook/globex-analytics.md",
            SeedTimestamp),
        new(
            "doc-globex-security-policy",
            GlobexTenantId,
            "Globex Corp Security Policy",
            "Globex Corp requires multi-factor authentication for all employees. Globex Corp retains audit logs for three years. Globex Corp Security Team reviews access monthly.",
            "policies/security.md",
            SeedTimestamp)
    ];
}
