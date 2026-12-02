namespace AgentFleet;

/// <summary>The files a rewrite round is shown: the ones it may write, and the ones it may only read.</summary>
internal sealed record RewriteFileSet(IReadOnlyList<RewriteFile> Writable, IReadOnlyList<RewriteFile> ReadOnly);
