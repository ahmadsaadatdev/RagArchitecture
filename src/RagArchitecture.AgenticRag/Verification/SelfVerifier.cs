using Microsoft.Extensions.AI;

namespace RagArchitecture.AgenticRag.Verification;

/// <summary>Structured output produced by the self-verification judge.</summary>
public sealed class SelfVerificationResult
{
    public bool IsSupported { get; set; }

    public double Confidence { get; set; }

    public List<string> Issues { get; set; } = [];

    public string? RefinedAnswer { get; set; }
}

/// <summary>
/// Agentic RAG self-verification stage: asks the LLM (with a JSON schema response format)
/// whether the draft answer is supported by the evidence collected through tool calls.
/// </summary>
public sealed class SelfVerifier
{
    private const string VerifierInstructions = """
        You are a strict verifier for an enterprise RAG system.
        Check whether EVERY claim in the draft answer is directly supported by the collected evidence.
        Return JSON with: isSupported (boolean), confidence (0..1), issues (string[]),
        refinedAnswer (a corrected answer grounded only in the evidence).
        """;

    private readonly IChatClient _chatClient;

    public SelfVerifier(IChatClient chatClient)
    {
        _chatClient = chatClient;
    }

    public async Task<SelfVerificationResult> VerifyAsync(
        string question,
        string draftAnswer,
        IReadOnlyList<string> evidence,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);

        var evidenceBlock = evidence.Count == 0
            ? "(no evidence collected)"
            : string.Join("\n", evidence.Select(e => $"- {e}"));

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, VerifierInstructions),
            new(ChatRole.User, $"Question: {question}\nDraft answer: {draftAnswer}\nEvidence:\n{evidenceBlock}")
        };

        var options = new ChatOptions
        {
            Temperature = 0f,
            ResponseFormat = ChatResponseFormat.ForJsonSchema<SelfVerificationResult>(
                schemaName: "self_verification",
                schemaDescription: "Self-verification result for an agent draft answer.")
        };

        var response = await _chatClient
            .GetResponseAsync<SelfVerificationResult>(messages, options, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return response.Result;
    }
}
