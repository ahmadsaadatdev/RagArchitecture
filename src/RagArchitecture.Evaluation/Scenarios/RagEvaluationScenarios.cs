using RagArchitecture.Core.Architecture;

namespace RagArchitecture.Evaluation.Scenarios;

/// <summary>
/// One end-to-end evaluation scenario: a question, the expected routing decision and
/// a ground-truth answer used by the Completeness evaluator.
/// </summary>
public sealed record RagEvaluationScenario(
    string Name,
    string TenantId,
    string Question,
    string GroundTruth,
    RagArchitectureKind ExpectedArchitecture);

/// <summary>Evaluation scenarios covering Classic RAG, Graph RAG and Agentic RAG for two tenants.</summary>
public static class RagEvaluationScenarios
{
    public static IReadOnlyList<RagEvaluationScenario> All { get; } =
    [
        new(
            "classic-support-response-time",
            "acme",
            "How long does Acme Retail Premium Support take to respond to critical incidents?",
            "Acme Retail Premium Support responds to critical incidents within one hour. Standard requests receive a response within four hours.",
            RagArchitectureKind.Classic),
        new(
            "classic-payment-record-retention",
            "acme",
            "How long are payment records retained in the EU region?",
            "Payment records are retained for seven years in the EU region.",
            RagArchitectureKind.Classic),
        new(
            "graph-companies-using-helios",
            "acme",
            "Which companies use Helios Database?",
            "Acme Retail uses Helios Database, Globex Corp uses Helios Database and Aurora Cloud provides Helios Database.",
            RagArchitectureKind.Graph),
        new(
            "graph-acme-connectivity",
            "acme",
            "How is Acme Retail connected to Helios Database and the EU region?",
            "Acme Retail uses Helios Database for payments processing, operates in the EU region and connects to Helios Database through the private network.",
            RagArchitectureKind.Graph),
        new(
            "agentic-order-status",
            "acme",
            "What is the status of order 1001?",
            "Order 1001 for Acme Retail is Paid: 5 x Helios Database Enterprise License, total $60,000, ordered 2026-11-02. Its shipment is In Transit with DHL Express, tracking DHL-ACME-1001, estimated delivery 2026-12-20.",
            RagArchitectureKind.Agentic),
        new(
            "agentic-shipment-tracking",
            "acme",
            "Track shipment for order 1002",
            "Shipment for order 1002 (Acme Retail) is Delivered by UPS, tracking UPS-ACME-1002, delivered 2026-12-05.",
            RagArchitectureKind.Agentic),
        new(
            "agentic-globex-delayed-shipment",
            "globex",
            "What is the status of order 2002?",
            "Order 2002 for Globex Corp is Processing: 1 x Helios Database Premium Support, total $12,000. Its shipment is Delayed with FedEx, tracking FDX-GLBX-2002, held at customs.",
            RagArchitectureKind.Agentic)
    ];
}
