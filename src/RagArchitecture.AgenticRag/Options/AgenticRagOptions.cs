namespace RagArchitecture.AgenticRag.Options;

/// <summary>Configuration for Agentic RAG ("AgenticRag" section).</summary>
public sealed class AgenticRagOptions
{
    public const string SectionName = "AgenticRag";

    public string AgentName { get; set; } = "EnterpriseCopilot";

    public int MaxToolIterations { get; set; } = 6;

    /// <summary>
    /// Optional base URL of the external shipments REST API. When empty, the plugin uses the
    /// built-in deterministic mock REST adapter so the solution runs fully offline.
    /// </summary>
    public string? ShipmentsApiBaseUrl { get; set; }

    /// <summary>Enables the Self-Verify → Refined Answer stage.</summary>
    public bool EnableSelfVerification { get; set; } = true;

    /// <summary>Maximum characters of a tool result kept in a citation snippet.</summary>
    public int CitationSnippetLength { get; set; } = 240;
}
