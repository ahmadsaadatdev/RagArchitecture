namespace RagArchitecture.Core.Architecture;

/// <summary>
/// The three RAG architectures implemented in this solution.
/// </summary>
public enum RagArchitectureKind
{
    /// <summary>Chunk → embed → VectorData/Qdrant → IChatClient → grounded answer.</summary>
    Classic = 0,

    /// <summary>Structured extraction → Neo4j → Cypher traversal → IChatClient → connected answer.</summary>
    Graph = 1,

    /// <summary>Agent Framework → automatic tool calling (SQL + Vector + REST plugins) → self-verify → refined answer.</summary>
    Agentic = 2
}
