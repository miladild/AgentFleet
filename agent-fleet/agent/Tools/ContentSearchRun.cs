using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>One content search: the expression it runs, the folder its result paths are shown relative to, and the lines found so far.</summary>
internal sealed record ContentSearchRun(Regex Regex, string DisplayRoot, List<string> Matches);
