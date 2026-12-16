using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Finds text that looks like a secret: a private key block, a common API key or token shape, a JWT, a "password=" pair or a bearer token.
/// It is a screen for the person reviewing the dataset, not a guarantee. A scan that runs out of time counts as a finding.
/// </summary>
internal static partial class ModelLabSecretScanner
{
    /// <summary>The longest time one pattern may run on one text, in milliseconds. A timeout is treated as a finding.</summary>
    private const int MatchTimeoutMilliseconds = 250;

    private static readonly Regex[] Patterns =
    [
        PrivateKeyBlock(),
        OpenAiStyleKey(),
        GitHubToken(),
        GitHubFineGrainedToken(),
        SlackToken(),
        AwsAccessKey(),
        GoogleApiKey(),
        HuggingFaceToken(),
        JsonWebToken(),
        PasswordPair(),
        BearerToken(),
    ];

    /// <summary>True when the text matches a secret pattern, or a pattern could not finish in time.</summary>
    public static bool LooksLikeSecret(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (Regex pattern in Patterns)
        {
            try
            {
                if (pattern.IsMatch(text))
                {
                    return true;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]{0,30}PRIVATE KEY-----", RegexOptions.CultureInvariant, MatchTimeoutMilliseconds)]
    private static partial Regex PrivateKeyBlock();

    [GeneratedRegex(@"\bsk-[A-Za-z0-9_-]{20,}", RegexOptions.CultureInvariant, MatchTimeoutMilliseconds)]
    private static partial Regex OpenAiStyleKey();

    [GeneratedRegex(@"\bgh[pousr]_[A-Za-z0-9]{20,}", RegexOptions.CultureInvariant, MatchTimeoutMilliseconds)]
    private static partial Regex GitHubToken();

    [GeneratedRegex(@"\bgithub_pat_[A-Za-z0-9_]{20,}", RegexOptions.CultureInvariant, MatchTimeoutMilliseconds)]
    private static partial Regex GitHubFineGrainedToken();

    [GeneratedRegex(@"\bxox[abposr]-[A-Za-z0-9-]{10,}", RegexOptions.CultureInvariant, MatchTimeoutMilliseconds)]
    private static partial Regex SlackToken();

    [GeneratedRegex(@"\bAKIA[0-9A-Z]{16}\b", RegexOptions.CultureInvariant, MatchTimeoutMilliseconds)]
    private static partial Regex AwsAccessKey();

    [GeneratedRegex(@"\bAIza[0-9A-Za-z_-]{35}\b", RegexOptions.CultureInvariant, MatchTimeoutMilliseconds)]
    private static partial Regex GoogleApiKey();

    [GeneratedRegex(@"\bhf_[A-Za-z0-9]{20,}", RegexOptions.CultureInvariant, MatchTimeoutMilliseconds)]
    private static partial Regex HuggingFaceToken();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}", RegexOptions.CultureInvariant, MatchTimeoutMilliseconds)]
    private static partial Regex JsonWebToken();

    [GeneratedRegex(@"(?i)\bpassword\s*=\s*\S+", RegexOptions.CultureInvariant, MatchTimeoutMilliseconds)]
    private static partial Regex PasswordPair();

    [GeneratedRegex(@"(?i)\bbearer\s+[A-Za-z0-9._~+/=-]{16,}", RegexOptions.CultureInvariant, MatchTimeoutMilliseconds)]
    private static partial Regex BearerToken();
}
