namespace AgentFleet;

/// <summary>One file a correction writes: its path, its full path, the bytes to write, the bytes it replaces (null for a new file), and the line changes.</summary>
internal sealed record FileWrite(string Path, string Full, byte[] Bytes, byte[]? Original, LineChange Change);
