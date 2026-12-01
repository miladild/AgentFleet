namespace AgentFleet;

// Sorts the exception that ended a round into the kinds the failure rules read (PlanFailure.Classify, in Planning/Domain). The
// exception types of the model server, the SSH client, the HTTP client and the worker workspace are named here, not in the rules.
internal static class FailureExceptions
{
    // The exception that ended a round, as the failure rules read it; null when the round ended with none.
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

    // The exception, or one inside it, is a failure of the network or of a machine rather than of the model's work.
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
                case System.ClientModel.ClientResultException { Status: 0 or 408 or 429 or >= 500 }:
                    return true;
                case AggregateException aggregate when aggregate.InnerExceptions.Any(inner => IsInfrastructure(inner)):
                    return true;
            }
        }

        return false;
    }
}
