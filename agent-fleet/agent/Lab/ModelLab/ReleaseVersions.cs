using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Version numbers of released packages, such as 2026.12.9. Only plain release numbers count here: a pre-release
/// (2026.12.10rc1), a development or post release is not a release for the lab.
/// </summary>
internal static class ReleaseVersions
{
    private static readonly Regex Plain = new(@"^[0-9]{1,9}(\.[0-9]{1,9})*\z", RegexOptions.CultureInvariant);

    /// <summary>True for a plain release number: digits and dots only, such as 2026.12.9, each part up to nine digits. Safe to put in a command or a folder name.</summary>
    public static bool IsPlain(string? text) => text is not null && Plain.IsMatch(text);

    /// <summary>
    /// Orders two plain release numbers part by part as numbers, so 2026.12.10 is newer than 2026.12.9. A missing part counts as zero.
    /// </summary>
    public static int Compare(string left, string right)
    {
        long[] a = Parts(left);
        long[] b = Parts(right);
        for (int index = 0; index < Math.Max(a.Length, b.Length); index++)
        {
            long x = index < a.Length ? a[index] : 0;
            long y = index < b.Length ? b[index] : 0;
            if (x != y) return x.CompareTo(y);
        }

        return 0;
    }

    /// <summary>True when the version meets one comparison with a bound, such as ">=" and "2026.12.7".</summary>
    public static bool Satisfies(string version, string op, string bound)
    {
        int order = Compare(version, bound);
        return op switch
        {
            ">=" => order >= 0,
            ">" => order > 0,
            "<=" => order <= 0,
            "<" => order < 0,
            "==" => order == 0,
            "!=" => order != 0,
            _ => false,
        };
    }

    private static long[] Parts(string version) => version.Split('.').Select(long.Parse).ToArray();
}
