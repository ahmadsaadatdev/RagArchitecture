using System.Net;
using System.Net.Sockets;

namespace RagArchitecture.Ai.Middleware;

/// <summary>
/// Identifies transient failures that are safe to retry (network errors, timeouts, 408/409/429/5xx).
/// </summary>
public static class TransientErrorDetector
{
    public static bool IsTransient(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case TimeoutException:
                case IOException:
                case SocketException:
                    return true;
                case HttpRequestException http:
                    if (http.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests ||
                        (int)http.StatusCode >= 500)
                    {
                        return true;
                    }

                    break;
                case OperationCanceledException:
                    // A cancelled token is not transient; this overload is evaluated with a non-cancelled token.
                    return true;
            }

            var typeName = current.GetType().Name;
            if (string.Equals(typeName, "ClientResultException", StringComparison.Ordinal))
            {
                var status = current.GetType().GetProperty("Status")?.GetValue(current);
                if (status is int code && (code is 408 or 409 or 429 || code >= 500))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
