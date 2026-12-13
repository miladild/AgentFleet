namespace AgentFleet;

/// <summary>Why a machine is down, since when, and what the health check last did about it.</summary>
internal sealed record NodeDiagnosis(string Cause, string Detail, DateTimeOffset SinceUtc, DateTimeOffset LastAttemptUtc, string LastAttempt);

/// <summary>The causes a diagnosis names, as the API sends them.</summary>
internal static class NodeCause
{
    /// <summary>The machine's name leads to no address.</summary>
    public const string NameNotResolved = "name_not_resolved";
    /// <summary>Nothing on the machine answers.</summary>
    public const string HostUnreachable = "host_unreachable";
    /// <summary>The machine is on, but attempts on the model port are dropped.</summary>
    public const string PortBlocked = "port_blocked";
    /// <summary>The machine is on, but nothing listens on the model port.</summary>
    public const string PortClosed = "port_closed";
    /// <summary>The model port is open, but the server does not answer the check.</summary>
    public const string ServerNotAnswering = "server_not_answering";
    /// <summary>The server answers, but the configured model is not installed.</summary>
    public const string ModelMissing = "model_missing";
    /// <summary>The server asks for credentials.</summary>
    public const string Authentication = "authentication";
}
