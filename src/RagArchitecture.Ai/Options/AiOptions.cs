namespace RagArchitecture.Ai.Options;

/// <summary>
/// AI provider + middleware configuration ("AI" section).
/// The provider is the only thing that changes when swapping LLM providers.
/// </summary>
public sealed class AiOptions
{
    public const string SectionName = "AI";

    public const int DefaultEmbeddingDimensions = 384;

    /// <summary>"Fake" (offline, deterministic) or "OpenAI" (any OpenAI-compatible endpoint).</summary>
    public string Provider { get; set; } = "Fake";

    /// <summary>Optional OpenAI-compatible endpoint. Empty means api.openai.com.</summary>
    public string? Endpoint { get; set; }

    public string? ApiKey { get; set; }

    public string ChatModel { get; set; } = "gpt-4o-mini";

    public string EmbeddingModel { get; set; } = "text-embedding-3-small";

    public int EmbeddingDimensions { get; set; } = DefaultEmbeddingDimensions;

    /// <summary>Enables Microsoft.Extensions.AI distributed caching middleware.</summary>
    public bool EnableCaching { get; set; } = true;

    /// <summary>Enables Microsoft.Extensions.AI OpenTelemetry middleware (GenAI semantic conventions).</summary>
    public bool EnableOpenTelemetry { get; set; } = true;

    /// <summary>When true, prompt/response content is attached to telemetry (use only in development).</summary>
    public bool EnableSensitiveData { get; set; }

    public int MaxRetries { get; set; } = 3;

    public int BaseDelayMilliseconds { get; set; } = 200;

    public string TelemetrySourceName { get; set; } = "RagArchitecture.AI";
}
