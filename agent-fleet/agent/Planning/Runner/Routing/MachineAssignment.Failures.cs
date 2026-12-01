using Renci.SshNet.Common;

namespace AgentFleet;

internal sealed partial class MachineAssignment
{
    internal static async Task<bool> IsWorkerCheckTransportFailureAsync(
        Exception exception, IWorkerWorkspaceSession workspace, CancellationToken cancellationToken)
    {
        bool commandTimedOut = false;
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is WorkerCommandTimeoutException)
            {
                commandTimedOut = true;
                break;
            }
        }

        return commandTimedOut
            ? !await workspace.AnswersAsync(cancellationToken)
            : IsWorkerTransportFailure(exception);
    }

    internal static bool IsWorkerTransportFailure(Exception? exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is Renci.SshNet.Common.SshAuthenticationException)
            {
                return false;
            }

            if (current is Renci.SshNet.Common.SshConnectionException or Renci.SshNet.Common.SshOperationTimeoutException or
                SshException or System.Net.Sockets.SocketException or TimeoutException)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A failure of the network or a machine rather than of the model's work: nothing answered, the connection
    /// broke, or Ollama said it was overloaded or down. Worth waiting for; a bad answer is not.
    /// </summary>
    internal static bool IsTransient(Exception exception)
        => FailureExceptions.IsInfrastructure(exception);
}
