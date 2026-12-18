using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenAI;
using RagArchitecture.Ai.Fake;
using RagArchitecture.Ai.Middleware;
using RagArchitecture.Ai.Options;
using System.ClientModel;

namespace RagArchitecture.Ai.Providers;

/// <summary>
/// Composition-root helpers for the AI layer.
/// Swapping LLM providers is a one-line change in Program.cs:
///   builder.Services.AddFakeAiProvider(builder.Configuration);
///   builder.Services.AddOpenAiCompatibleAiProvider(builder.Configuration);
/// or simply change AI:Provider in configuration.
/// </summary>
public static class AiServiceCollectionExtensions
{
    /// <summary>
    /// Registers IChatClient and IEmbeddingGenerator with the middleware pipeline
    /// (Logging → OpenTelemetry → Distributed Caching → Retries) for the configured provider.
    /// </summary>
    public static IServiceCollection AddRagAi(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<AiOptions>().Bind(configuration.GetSection(AiOptions.SectionName));

        var provider = configuration[$"{AiOptions.SectionName}:Provider"] ?? "Fake";
        return string.Equals(provider, "OpenAI", StringComparison.OrdinalIgnoreCase)
            ? services.AddOpenAiCompatibleAiProvider(configuration)
            : services.AddFakeAiProvider(configuration);
    }

    /// <summary>
    /// Offline deterministic provider (default). Lets the whole solution run and be tested without API keys.
    /// </summary>
    public static IServiceCollection AddFakeAiProvider(this IServiceCollection services, IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (configuration is not null)
        {
            services.AddOptions<AiOptions>().Bind(configuration.GetSection(AiOptions.SectionName));
        }

        services.AddOptions<AiOptions>();
        EnsureDistributedCache(services);

        services.TryAddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AiOptions>>().Value;
            return new FakeChatClient(string.IsNullOrWhiteSpace(options.ChatModel) ? "fake-rag-model" : options.ChatModel);
        });

        services.TryAddSingleton<IChatClient>(sp =>
            BuildChatPipeline(sp, sp.GetRequiredService<FakeChatClient>()).Build(sp));

        services.TryAddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AiOptions>>().Value;
            var inner = new FakeEmbeddingGenerator(options.EmbeddingDimensions);
            return BuildEmbeddingPipeline(sp, inner);
        });

        return services;
    }

    /// <summary>
    /// OpenAI-compatible provider (OpenAI, Azure OpenAI-compatible gateways, local OpenAI-compatible servers).
    /// Requires AI:ApiKey and optionally AI:Endpoint.
    /// </summary>
    public static IServiceCollection AddOpenAiCompatibleAiProvider(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<AiOptions>().Bind(configuration.GetSection(AiOptions.SectionName));
        EnsureDistributedCache(services);

        services.TryAddSingleton<IChatClient>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AiOptions>>().Value;
            var openAiClient = CreateOpenAiClient(options);
            IChatClient inner = openAiClient.GetChatClient(options.ChatModel).AsIChatClient();
            return BuildChatPipeline(sp, inner).Build(sp);
        });

        services.TryAddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AiOptions>>().Value;
            var openAiClient = CreateOpenAiClient(options);
            var inner = openAiClient.GetEmbeddingClient(options.EmbeddingModel).AsIEmbeddingGenerator(options.EmbeddingDimensions);
            return BuildEmbeddingPipeline(sp, inner);
        });

        return services;
    }

    private static OpenAIClient CreateOpenAiClient(AiOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            throw new InvalidOperationException("AI:ApiKey is required when AI:Provider is 'OpenAI'. Set it via configuration, user-secrets or environment variables (AI__ApiKey).");
        }

        var credential = new ApiKeyCredential(options.ApiKey);
        return string.IsNullOrWhiteSpace(options.Endpoint)
            ? new OpenAIClient(credential)
            : new OpenAIClient(credential, new OpenAIClientOptions { Endpoint = new Uri(options.Endpoint) });
    }

    private static ChatClientBuilder BuildChatPipeline(IServiceProvider services, IChatClient inner)
    {
        var options = services.GetRequiredService<IOptions<AiOptions>>().Value;
        var loggerFactory = services.GetRequiredService<ILoggerFactory>();

        // Middleware order: outermost runs first.
        // Logging -> OpenTelemetry -> Caching -> Retries -> provider
        var builder = new ChatClientBuilder(inner).UseLogging(loggerFactory);

        if (options.EnableOpenTelemetry)
        {
            builder.UseOpenTelemetry(loggerFactory, options.TelemetrySourceName, client =>
            {
                client.EnableSensitiveData = options.EnableSensitiveData;
            });
        }

        if (options.EnableCaching)
        {
            var cache = services.GetService<IDistributedCache>();
            if (cache is not null)
            {
                builder.UseDistributedCache(cache, static _ => { });
            }
        }

        builder.UseRetry(options);
        return builder;
    }

    private static IEmbeddingGenerator<string, Embedding<float>> BuildEmbeddingPipeline(
        IServiceProvider services,
        IEmbeddingGenerator<string, Embedding<float>> inner)
    {
        var options = services.GetRequiredService<IOptions<AiOptions>>().Value;
        var loggerFactory = services.GetRequiredService<ILoggerFactory>();

        var builder = new EmbeddingGeneratorBuilder<string, Embedding<float>>(inner).UseLogging(loggerFactory);

        if (options.EnableOpenTelemetry)
        {
            builder.UseOpenTelemetry(loggerFactory, options.TelemetrySourceName, generator =>
            {
                generator.EnableSensitiveData = options.EnableSensitiveData;
            });
        }

        if (options.EnableCaching)
        {
            var cache = services.GetService<IDistributedCache>();
            if (cache is not null)
            {
                builder.UseDistributedCache(cache, static _ => { });
            }
        }

        builder.UseRetry(options);
        return builder.Build(services);
    }

    private static void EnsureDistributedCache(IServiceCollection services)
    {
        if (!services.Any(d => d.ServiceType == typeof(IDistributedCache)))
        {
            services.AddDistributedMemoryCache();
        }
    }
}
