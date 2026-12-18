using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace RagArchitecture.Ai.Middleware;

/// <summary>
/// Chat client middleware: retries transient failures with exponential backoff.
/// Retries a streaming call only while no update has been yielded yet.
/// </summary>
public sealed class RetryChatClient : DelegatingChatClient
{
    private readonly int _maxRetries;
    private readonly TimeSpan _baseDelay;
    private readonly ILogger? _logger;
    private readonly Func<Exception, bool> _shouldRetry;

    public RetryChatClient(
        IChatClient innerClient,
        int maxRetries,
        TimeSpan baseDelay,
        ILogger? logger = null,
        Func<Exception, bool>? shouldRetry = null)
        : base(innerClient)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxRetries);
        _maxRetries = maxRetries;
        _baseDelay = baseDelay < TimeSpan.Zero ? TimeSpan.Zero : baseDelay;
        _logger = logger;
        _shouldRetry = shouldRetry ?? TransientErrorDetector.IsTransient;
    }

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var materialized = messages as IList<ChatMessage> ?? messages.ToList();

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await InnerClient.GetResponseAsync(materialized, options, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < _maxRetries && !cancellationToken.IsCancellationRequested && _shouldRetry(ex))
            {
                var delay = GetDelay(attempt);
                _logger?.LogWarning(ex, "Chat request failed (attempt {Attempt}/{MaxAttempts}); retrying in {DelayMs} ms.", attempt + 1, _maxRetries + 1, delay.TotalMilliseconds);
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var materialized = messages as IList<ChatMessage> ?? messages.ToList();

        for (var attempt = 0; ; attempt++)
        {
            var yieldedAny = false;
            var completed = false;
            var enumerator = InnerClient.GetStreamingResponseAsync(materialized, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
            try
            {
                while (true)
                {
                    ChatResponseUpdate current;
                    try
                    {
                        if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
                        {
                            completed = true;
                            break;
                        }

                        current = enumerator.Current;
                    }
                    catch (Exception ex) when (!yieldedAny && attempt < _maxRetries && !cancellationToken.IsCancellationRequested && _shouldRetry(ex))
                    {
                        var delay = GetDelay(attempt);
                        _logger?.LogWarning(ex, "Streaming chat request failed before first update (attempt {Attempt}/{MaxAttempts}); retrying in {DelayMs} ms.", attempt + 1, _maxRetries + 1, delay.TotalMilliseconds);
                        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                        break;
                    }

                    yieldedAny = true;
                    yield return current;
                }
            }
            finally
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
            }

            if (completed)
            {
                yield break;
            }
        }
    }

    private TimeSpan GetDelay(int attempt)
    {
        var factor = Math.Pow(2, Math.Min(attempt, 8));
        return TimeSpan.FromMilliseconds(_baseDelay.TotalMilliseconds * factor);
    }
}
