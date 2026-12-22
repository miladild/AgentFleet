using System.Globalization;

namespace AgentFleet;

/// <summary>Reads how long a server's Retry-After header asks the fleet to wait, and keeps it within what the fleet is willing to wait.</summary>
internal static class RetryAfter
{
    // A server that asks for a year is not read literally: every caller keeps the wait to a few seconds, and this keeps the arithmetic far from overflowing.
    private static readonly TimeSpan MostRead = TimeSpan.FromDays(365);

    /// <summary>
    /// How long to wait before asking again: what the header's value says (a number of seconds, or the date to wait until), or the
    /// fallback when there is no value or it cannot be read; either way kept between the shortest and the longest wait.
    /// </summary>
    /// <param name="value">The header's value, or null when the answer has no such header.</param>
    /// <param name="now">The time a date in the header is counted from.</param>
    /// <param name="fallback">The wait when the header says nothing usable.</param>
    /// <param name="shortest">The least wait that is given.</param>
    /// <param name="longest">The most wait that is given.</param>
    public static TimeSpan Delay(string? value, DateTimeOffset now, TimeSpan fallback, TimeSpan shortest, TimeSpan longest)
    {
        TimeSpan delay = Read(value, now) ?? fallback;
        return delay < shortest ? shortest : delay > longest ? longest : delay;
    }

    // The seconds or the date a header value gives; null when it gives neither. A date that has passed is no wait at all.
    private static TimeSpan? Read(string? value, DateTimeOffset now)
    {
        string text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return null;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
        {
            return double.IsFinite(seconds) && seconds >= 0 ? TimeSpan.FromSeconds(Math.Min(seconds, MostRead.TotalSeconds)) : null;
        }

        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset date))
        {
            TimeSpan wait = date - now;
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait > MostRead ? MostRead : wait;
        }

        return null;
    }
}
