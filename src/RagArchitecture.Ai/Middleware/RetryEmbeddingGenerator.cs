using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace RagArchitecture.Ai.Middleware;

/// <summary>
/// Embedding generator middleware: retries transient failures with exponential backoff.
/// </summary>
public sealed class RetryEmbeddingGenerator : DelegatingEmbeddingGenerator<string, Embedding<float>>
{
    private readonly int _maxRetries;
    private readonly TimeSpan _baseDelay;
    private readonly ILogger? _logger;
    private readonly Func<Exception, bool> _shouldRetry;

    public RetryEmbeddingGenerator(
        IEmbeddingGenerator<string, Embedding<float>> innerGenerator,
        int maxRetries,
        TimeSpan baseDelay,
        ILogger? logger = null,
        Func<Exception, bool>? shouldRetry = null)
        : base(innerGenerator)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxRetries);
        _maxRetries = maxRetries;
        _baseDelay = baseDelay < TimeSpan.Zero ? TimeSpan.Zero : baseDelay;
        _logger = logger;
        _shouldRetry = shouldRetry ?? TransientErrorDetector.IsTransient;
    }

    public override async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var materialized = values as IList<string> ?? values.ToList();

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await InnerGenerator.GenerateAsync(materialized, options, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < _maxRetries && !cancellationToken.IsCancellationRequested && _shouldRetry(ex))
            {
                var delay = TimeSpan.FromMilliseconds(_baseDelay.TotalMilliseconds * Math.Pow(2, Math.Min(attempt, 8)));
                _logger?.LogWarning(ex, "Embedding request failed (attempt {Attempt}/{MaxAttempts}); retrying in {DelayMs} ms.", attempt + 1, _maxRetries + 1, delay.TotalMilliseconds);
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
