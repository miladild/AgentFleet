using Renci.SshNet.Common;

namespace AgentFleet;

/// <summary>Turns Docker and connection errors into a plain sentence and, when one is known, a step the user can take.</summary>
internal static partial class SandboxSetup
{
    /// <summary>
    /// Turns a Docker error into a short detail and, for the known cases (sudo asks for a password, permission denied,
    /// the daemon is not running, Docker is not installed), a hint for fixing it. Any other error is shown as its first line.
    /// </summary>
    internal static (string Detail, string? Hint) ExplainDocker(string error, bool remote, string user)
    {
        string text = error.Trim();
        string where = remote ? "that machine" : "this computer";
        if (text.Contains("a password is required", StringComparison.OrdinalIgnoreCase) || text.StartsWith("sudo:", StringComparison.OrdinalIgnoreCase))
        {
            return ("sudo asked for a password, which the fleet cannot type.",
                $"On {where}, add {user} to the docker group (sudo usermod -aG docker {user}) and untick Use sudo, or allow {user} to run docker with sudo without a password.");
        }

        if (text.Contains("permission denied", StringComparison.OrdinalIgnoreCase))
        {
            return ($"The account {user} is not allowed to use Docker on {where}.",
                $"On {where}: sudo usermod -aG docker {user}, then sign out and back in{(remote ? string.Empty : " and restart the fleet")}. Or tick Use sudo if {user} may run sudo without a password.");
        }

        if (text.Contains("Cannot connect to the Docker daemon", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("error during connect", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("docker daemon is not running", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("cannot find the file specified", StringComparison.OrdinalIgnoreCase))
        {
            return ($"Docker is installed on {where} but not running.",
                remote || OperatingSystem.IsLinux()
                    ? $"Start it on {where}: sudo systemctl start docker (and sudo systemctl enable docker to start it at boot)."
                    : "Start Docker Desktop and wait until it says Docker is running, then test again.");
        }

        if (text.Contains("not found", StringComparison.OrdinalIgnoreCase) || text.Contains("not recognized", StringComparison.OrdinalIgnoreCase))
        {
            return ($"Docker is not installed on {where}.", InstallDockerHint(remote));
        }

        return (text.Length == 0 ? "Docker did not answer." : FirstLine(text), null);
    }

    private static string InstallDockerHint(bool remote) =>
        remote || OperatingSystem.IsLinux()
            ? "Install Docker Engine (https://docs.docker.com/engine/install/, or: curl -fsSL https://get.docker.com | sh), then add the account to the docker group."
            : "Install Docker Desktop from https://www.docker.com/products/docker-desktop/ and start it. Or run the sandbox on another machine over SSH.";

    private static string ConnectProblem(string host, int port, Exception exception) => exception switch
    {
        System.Net.Sockets.SocketException socket when socket.SocketErrorCode == System.Net.Sockets.SocketError.HostNotFound =>
            $"There is no machine called {host} on the network.",
        System.Net.Sockets.SocketException socket when socket.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionRefused =>
            $"{host} refused the connection on port {port}: no SSH server is listening there.",
        SshOperationTimeoutException or TimeoutException or System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.TimedOut } =>
            $"{host} did not answer on port {port} within 15 seconds.",
        _ => $"Could not connect to {host}:{port}: {exception.Message}"
    };

    private static string FirstLine(string text)
    {
        string line = text.Trim().Split('\n')[0].Trim();
        return line.Length > 400 ? line[..400] + "..." : line;
    }
}
