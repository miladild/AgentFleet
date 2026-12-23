namespace AgentFleet;

/// <summary>
/// Sorts the exception that ended a round into the kinds the failure rules read (PlanFailure.Classify, in the
/// planning domain). The exception types of the model server, the SSH client, the HTTP client and the worker
/// workspace are named here, not in the rules.
/// </summary>
internal static class FailureExceptions
{
    /// <summary>
    /// Describes the exception that ended a round, as the failure rules read it; null when the round ended with none.
    /// </summary>
    public static FailureCause? Describe(Exception? exception)
    {
        if (exception is null)
        {
            return null;
        }

        FailureCauseKind kind = exception switch
        {
            WorkerPathRefusedException => FailureCauseKind.PathRefused,
            _ when IsInfrastructure(exception) => FailureCauseKind.Infrastructure,
            UnauthorizedAccessException => FailureCauseKind.Unauthorized,
            _ => FailureCauseKind.Other
        };
        return new FailureCause(exception.ToString(), kind);
    }

    /// <summary>
    /// Whether the exception, or one inside it, is a failure of the network or of a machine rather than of the model's
    /// work.
    /// </summary>
    internal static bool IsInfrastructure(Exception? exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (PlanFailure.IsMissingLlamaServer(current.Message)) return true;
            switch (current)
            {
                case OllamaSharp.Models.Exceptions.ModelDoesNotSupportToolsException:
                    return false;
                case Renci.SshNet.Common.SshConnectionException or Renci.SshNet.Common.SshOperationTimeoutException:
                    return true;
                case OllamaSharp.Models.Exceptions.OllamaException:
                case HttpRequestException or System.Net.Sockets.SocketException or IOException or TimeoutException:
                // 409 is the fleet's own refusal to send a request to an engine while an Ollama model holds the graphics card it needs
                // (GraphicsCardGuardHandler, and OllamaCardGuardHandler for the other way round): the machine cannot take the request now and takes it once the card is free, so it is waited for.
                case System.ClientModel.ClientResultException { Status: 0 or 408 or 409 or 429 or >= 500 }:
                    return true;
                case AggregateException aggregate when aggregate.InnerExceptions.Any(inner => IsInfrastructure(inner)):
                    return true;
            }
        }

        return false;
    }
}
