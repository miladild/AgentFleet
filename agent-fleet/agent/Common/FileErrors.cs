namespace AgentFleet;

/// <summary>
/// Named catch filters for code that reads or writes files. Each method matches exactly the exception types that the
/// call sites using it have always caught, so a site's filter says which failures it expects and nothing wider.
/// </summary>
internal static class FileErrors
{
    /// <summary>
    /// Matches the failures of a file operation that is missing its target, locked or denied access to it.
    /// </summary>
    /// <param name="exception">The exception caught by the surrounding catch block.</param>
    /// <returns>True for an I/O or access-denied exception.</returns>
    internal static bool IsExpected(Exception exception) =>
        exception is IOException or UnauthorizedAccessException;

    /// <summary>
    /// Matches the file failures of <see cref="IsExpected"/> plus a JSON parse error, for files whose contents are read
    /// as JSON.
    /// </summary>
    /// <param name="exception">The exception caught by the surrounding catch block.</param>
    /// <returns>True for an I/O, access-denied or JSON parse exception.</returns>
    internal static bool IsExpectedOrJson(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException;

    /// <summary>
    /// Matches the file failures of <see cref="IsExpected"/> plus the argument and unsupported-operation errors that
    /// path handling can raise for a bad or unsupported path.
    /// </summary>
    /// <param name="exception">The exception caught by the surrounding catch block.</param>
    /// <returns>True for an I/O, access-denied, argument or not-supported exception.</returns>
    internal static bool IsExpectedOrArgument(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
