using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel.Text;
using RagArchitecture.ClassicRag.Options;

namespace RagArchitecture.ClassicRag.Chunking;

/// <summary>Semantic chunking abstraction (text → chunks).</summary>
public interface ITextChunker
{
    IReadOnlyList<string> Chunk(string text);
}

/// <summary>
/// Text chunker built on Semantic Kernel's <see cref="TextChunker"/>:
/// SplitPlainTextLines → SplitPlainTextParagraphs(maxTokens, overlap).
/// </summary>
public sealed class SemanticKernelTextChunker : ITextChunker
{
    private readonly ClassicRagOptions _options;

    public SemanticKernelTextChunker(IOptions<ClassicRagOptions> options)
    {
        _options = options.Value;
    }

    public IReadOnlyList<string> Chunk(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();

#pragma warning disable SKEXP0050 // TextChunker is marked experimental in Semantic Kernel.
        var lines = TextChunker.SplitPlainTextLines(normalized, Math.Max(20, _options.MaxTokensPerLine));
        var paragraphs = TextChunker.SplitPlainTextParagraphs(
            lines,
            Math.Max(40, _options.MaxTokensPerParagraph),
            Math.Max(0, _options.OverlapTokens));
#pragma warning restore SKEXP0050

        return paragraphs
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();
    }
}
