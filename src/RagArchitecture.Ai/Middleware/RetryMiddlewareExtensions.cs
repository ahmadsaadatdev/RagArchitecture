using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RagArchitecture.Ai.Options;

namespace RagArchitecture.Ai.Middleware;

/// <summary>
/// Registers the custom retry middleware on Microsoft.Extensions.AI builders.
/// </summary>
public static class RetryMiddlewareExtensions
{
    public static ChatClientBuilder UseRetry(this ChatClientBuilder builder, AiOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);

        return builder.Use((inner, services) => new RetryChatClient(
            inner,
            options.MaxRetries,
            TimeSpan.FromMilliseconds(options.BaseDelayMilliseconds),
            services.GetService<ILoggerFactory>()?.CreateLogger<RetryChatClient>()));
    }

    public static EmbeddingGeneratorBuilder<string, Embedding<float>> UseRetry(
        this EmbeddingGeneratorBuilder<string, Embedding<float>> builder,
        AiOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);

        return builder.Use((inner, services) => new RetryEmbeddingGenerator(
            inner,
            options.MaxRetries,
            TimeSpan.FromMilliseconds(options.BaseDelayMilliseconds),
            services.GetService<ILoggerFactory>()?.CreateLogger<RetryEmbeddingGenerator>()));
    }
}
