namespace RagArchitecture.Core.Options;

/// <summary>
/// Storage configuration ("Storage" section): vector database (Qdrant or in-memory) and
/// graph database (Neo4j or in-memory). Both providers support a graceful in-memory fallback
/// for local development and unit tests when the Docker containers are not running.
/// </summary>
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>"Qdrant" or "InMemory".</summary>
    public string VectorStore { get; set; } = "Qdrant";

    public string QdrantHost { get; set; } = "localhost";

    /// <summary>Qdrant gRPC port (Qdrant.Client uses gRPC, not the REST port).</summary>
    public int QdrantPort { get; set; } = 6334;

    public string? QdrantApiKey { get; set; }

    public string CollectionName { get; set; } = "rag_knowledge_chunks";

    /// <summary>"Neo4j" or "InMemory".</summary>
    public string GraphStore { get; set; } = "Neo4j";

    public string Neo4jUri { get; set; } = "bolt://localhost:7687";

    public string Neo4jUser { get; set; } = "neo4j";

    public string Neo4jPassword { get; set; } = "rag-password";

    public string Neo4jDatabase { get; set; } = "neo4j";

    /// <summary>
    /// When true and the external database is unreachable, the pipeline transparently uses the
    /// in-process provider (with a logged warning). Set to false in production / integration tests.
    /// </summary>
    public bool AllowInMemoryFallback { get; set; } = true;

    /// <summary>Timeout for the startup connectivity probe.</summary>
    public int ProbeTimeoutSeconds { get; set; } = 2;
}
