using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RagArchitecture.Ai.Fake;
using RagArchitecture.Ai.Middleware;
using RagArchitecture.Ai.Options;
using RagArchitecture.ClassicRag.Chunking;
using RagArchitecture.ClassicRag.Options;
using RagArchitecture.Core.Architecture;
using RagArchitecture.Core.Routing;

namespace RagArchitecture.Tests;

public sealed class UnitTests
{
    // ---------------------------------------------------------------- Routing heuristics

    [Theory]
    [InlineData("What is Acme Retail's premium support policy?", RagArchitectureKind.Classic)]
    [InlineData("Which companies use Helios Database?", RagArchitectureKind.Graph)]
    [InlineData("What is the status of order 1001?", RagArchitectureKind.Agentic)]
    [InlineData("Tell me about Aurora Cloud.", RagArchitectureKind.Classic)] // default = start with Classic RAG
    public void Routing_heuristics_follow_the_rule_of_thumb(string question, RagArchitectureKind expected)
    {
        var decision = RoutingHeuristics.Classify(question);

        Assert.Equal(expected, decision.Selected);
        Assert.False(string.IsNullOrWhiteSpace(decision.Reasoning));
        Assert.InRange(decision.Confidence, 0.5, 1.0);
    }

    // ---------------------------------------------------------------- Text chunker

    [Fact]
    public void Semantic_kernel_chunker_returns_single_chunk_for_short_text()
    {
        var chunker = new SemanticKernelTextChunker(Options.Create(new ClassicRagOptions()));
        var chunks = chunker.Chunk("Aurora Cloud provides Helios Database. Helios Database stores payment records.");
        Assert.Single(chunks);
        Assert.Contains("Helios Database", chunks[0]);
    }

    [Fact]
    public void Semantic_kernel_chunker_splits_long_text_with_overlap_and_ignores_empty_text()
    {
        var options = new ClassicRagOptions { MaxTokensPerLine = 12, MaxTokensPerParagraph = 30, OverlapTokens = 5 };
        var chunker = new SemanticKernelTextChunker(Options.Create(options));

        var sentence = string.Join(" ", Enumerable.Repeat("Helios Database encrypts payment records and audit logs.", 40));
        var chunks = chunker.Chunk(sentence);

        Assert.True(chunks.Count > 1, $"Expected multiple chunks but got {chunks.Count}.");
        Assert.All(chunks, c => Assert.False(string.IsNullOrWhiteSpace(c)));
        Assert.Empty(chunker.Chunk("   "));
    }

    // ---------------------------------------------------------------- Fake embedding generator

    [Fact]
    public async Task Fake_embedding_generator_is_deterministic_normalized_and_semantically_ordered()
    {
        var generator = new FakeEmbeddingGenerator(384);

        var embeddings = await generator.GenerateAsync(
        [
            "payment records retention policy",
            "how long are payment records retained",
            "completely unrelated topic about spacecraft propulsion"
        ]);

        Assert.Equal(3, embeddings.Count);
        Assert.Equal(384, embeddings[0].Dimensions);
        Assert.Equal(1d, Math.Sqrt(embeddings[0].Vector.Span.ToArray().Sum(v => v * v)), 3);

        var again = await generator.GenerateAsync(["payment records retention policy"]);
        Assert.Equal(embeddings[0].Vector.ToArray(), again[0].Vector.ToArray());

        var similar = FakeEmbeddingGenerator.CosineSimilarity(embeddings[0].Vector.Span, embeddings[1].Vector.Span);
        var unrelated = FakeEmbeddingGenerator.CosineSimilarity(embeddings[0].Vector.Span, embeddings[2].Vector.Span);
        Assert.True(similar > unrelated, $"similar={similar}, unrelated={unrelated}");
    }

    // ---------------------------------------------------------------- Retry middleware

    [Fact]
    public async Task Retry_chat_client_retries_transient_failures_with_backoff()
    {
        var inner = new FlakyChatClient(failuresBeforeSuccess: 2, new HttpRequestException("upstream 503", null, System.Net.HttpStatusCode.ServiceUnavailable));
        var retry = new RetryChatClient(inner, maxRetries: 3, baseDelay: TimeSpan.FromMilliseconds(1));

        var response = await retry.GetResponseAsync([new ChatMessage(ChatRole.User, "hello")]);

        Assert.Equal("ok", response.Text);
        Assert.Equal(3, inner.Attempts);
    }

    [Fact]
    public async Task Retry_chat_client_does_not_retry_non_transient_errors()
    {
        var inner = new FlakyChatClient(failuresBeforeSuccess: 5, new InvalidOperationException("bad request"));
        var retry = new RetryChatClient(inner, maxRetries: 3, baseDelay: TimeSpan.FromMilliseconds(1));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            retry.GetResponseAsync([new ChatMessage(ChatRole.User, "hello")]));
        Assert.Equal(1, inner.Attempts);
    }

    [Fact]
    public async Task Retry_embedding_generator_retries_transient_failures()
    {
        var inner = new FlakyEmbeddingGenerator(failuresBeforeSuccess: 2);
        var retry = new RetryEmbeddingGenerator(inner, maxRetries: 3, baseDelay: TimeSpan.FromMilliseconds(1));

        var embeddings = await retry.GenerateAsync(["hello"]);

        Assert.Single(embeddings);
        Assert.Equal(3, inner.Attempts);
    }

    [Fact]
    public async Task Middleware_builder_composes_with_fake_provider()
    {
        var options = new AiOptions
        {
            MaxRetries = 2,
            BaseDelayMilliseconds = 1,
            EnableCaching = true,
            EnableOpenTelemetry = true,
            TelemetrySourceName = "RagArchitecture.Tests"
        };

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDistributedMemoryCache();
        var provider = services.BuildServiceProvider();

        var builder = new ChatClientBuilder(new FakeChatClient())
            .UseLogging(Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance)
            .UseRetry(options);
        builder.UseDistributedCache(provider.GetRequiredService<Microsoft.Extensions.Caching.Distributed.IDistributedCache>());

        var client = builder.Build(provider);
        var reply = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Question: What is the support policy?\nContext:\n[1] (Title: Support)\nPremium Support responds within one hour.\nQuestion: What is the support policy?")]);

        Assert.False(string.IsNullOrWhiteSpace(reply.Text));
    }

    private sealed class FlakyChatClient(int failuresBeforeSuccess, Exception failure) : IChatClient
    {
        public int Attempts { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Attempts++;
            if (Attempts <= failuresBeforeSuccess)
            {
                throw failure;
            }

            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class FlakyEmbeddingGenerator(int failuresBeforeSuccess) : IEmbeddingGenerator<string, Embedding<float>>
    {
        private static readonly float[] UnitVector = [1f, 0f, 0f];

        public int Attempts { get; private set; }

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            Attempts++;
            if (Attempts <= failuresBeforeSuccess)
            {
                throw new TimeoutException("embedding endpoint timed out");
            }

            return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>([new Embedding<float>(UnitVector)]));
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
