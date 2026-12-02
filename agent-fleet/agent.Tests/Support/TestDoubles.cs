using System.Net;
using System.Text;

namespace AgentFleet.Tests;

// Shared fakes for the plan runner tests.
internal static class TestDoubles
{
    // A diagram validator that says every diagram is valid.
    public static readonly IDiagramValidator Valid = new AlwaysValidDiagramValidator();

    // The output of a check command that passed.
    public static string Pass(string _) => "Exit code: 0\n--- stdout ---\nok";

    /// <summary>
    /// The output of a check command that failed, with one "FAILED" line for each failing test name.
    /// </summary>
    public static string FailWith(params string[] failing) =>
        Failed(string.Join("\n", failing.Select(name => "FAILED " + name)));

    /// <summary>
    /// The output of a check command that failed with a plain error line.
    /// </summary>
    public static string FailWithError(string _) => Failed("error");

    /// <summary>
    /// The output of a check command that failed with a C# compiler error.
    /// </summary>
    public static string FailCompile(string _) => Failed("error CS1002: ; expected");

    /// <summary>
    /// The output of a check command that failed with an assertion message.
    /// </summary>
    public static string FailAssertion(string _) => Failed("AssertionError: expected 3 got 2");

    private static string Failed(string stdout) => "Exit code: 1\n--- stdout ---\n" + stdout;

    /// <summary>
    /// Builds an HTTP reply whose body is the given JSON text.
    /// </summary>
    /// <param name="body">The JSON text of the reply.</param>
    /// <param name="status">The status code of the reply.</param>
    /// <returns>The reply.</returns>
    public static HttpResponseMessage JsonReply(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class AlwaysValidDiagramValidator : IDiagramValidator
    {
        public Task<DiagramCheck> CheckAsync(string code, CancellationToken cancellationToken) =>
            Task.FromResult(new DiagramCheck(true, true, code, null));
    }
}
