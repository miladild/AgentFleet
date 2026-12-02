namespace AgentFleet;

/// <summary>A one-time sign-in to a machine with its password. The password is kept out of the printed form.</summary>
internal sealed record SshPasswordLogin(string Host, int Port, string User, string Password)
{
    /// <summary>
    /// Shows the sign-in target as user, host and port; the password is left out.
    /// </summary>
    public override string ToString() => $"{User}@{Host}:{Port}";
}
