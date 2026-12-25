using RagArchitecture.Evaluation.Reporting;

namespace RagArchitecture.Api.Endpoints;

/// <summary>
/// Manual request validation for minimal API handlers. Returns an error message for invalid input
/// (mapped to 400 Bad Request) or <c>null</c> when the request is acceptable.
/// </summary>
internal static class ApiValidation
{
    public static string? ValidateAsk(AskRequest? request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Question))
        {
            return "Question is required.";
        }

        if (request.Question.Trim().Length > ApiLimits.MaxQuestionLength)
        {
            return $"Question must be at most {ApiLimits.MaxQuestionLength} characters.";
        }

        if (request.TopK is < ApiLimits.MinTopK or > ApiLimits.MaxTopK)
        {
            return $"topK must be between {ApiLimits.MinTopK} and {ApiLimits.MaxTopK}.";
        }

        return null;
    }

    public static string? ValidateExecutionName(string? executionName)
    {
        if (string.IsNullOrEmpty(executionName))
        {
            // A null/empty name lets the evaluation runner generate a safe timestamped default.
            return null;
        }

        return RagEvaluationRunner.IsValidExecutionName(executionName)
            ? null
            : $"executionName may only contain ASCII letters, digits, '-' and '_' and must be at most {RagEvaluationRunner.MaxExecutionNameLength} characters.";
    }
}
