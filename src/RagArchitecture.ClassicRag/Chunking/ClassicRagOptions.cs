namespace RagArchitecture.ClassicRag.Options;

/// <summary>Chunking and retrieval settings for Classic RAG ("ClassicRag" section).</summary>
public sealed class ClassicRagOptions
{
    public const string SectionName = "ClassicRag";

    public int MaxTokensPerLine { get; set; } = 120;

    public int MaxTokensPerParagraph { get; set; } = 180;

    public int OverlapTokens { get; set; } = 30;

    public int DefaultTopK { get; set; } = 4;

    /// <summary>Maximum characters of a chunk kept in a citation snippet.</summary>
    public int CitationSnippetLength { get; set; } = 220;
}
