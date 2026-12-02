using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Runs the project HTTP request tool: sends the request with its headers and body, and formats the response,
/// pretty-printing JSON.
/// </summary>
internal static partial class ProjectTools
{
    /// <summary>
    /// Calls an HTTP API and returns the status, the main headers and the body as it is (JSON is pretty-printed), for
    /// trying out a local server the user is building or any REST API.
    /// </summary>
    public static async Task<string> HttpRequestAsync(
        HttpToolRequest call,
        IHttpClientFactory httpClientFactory,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(call.Url, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
        {
            return "Error: url must be an absolute http or https address.";
        }

        var httpMethod = new HttpMethod(string.IsNullOrWhiteSpace(call.Method) ? "GET" : call.Method.Trim().ToUpperInvariant());
        using var request = new HttpRequestMessage(httpMethod, uri);
        string? headerError = ApplyHeaders(request, call.Headers, out string? contentType);
        if (headerError is not null)
        {
            return headerError;
        }

        ApplyBody(request, call.Body, contentType);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            HttpClient client = httpClientFactory.CreateClient(WebTools.HttpClientName);
            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
            string text = await response.Content.ReadAsStringAsync(cancellationToken);
            text = PrettyPrintJson(text, response.Content.Headers.ContentType?.MediaType);
            return DescribeResponse(response, stopwatch, text);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or FormatException)
        {
            logger.LogInformation("http_request to {Url} failed: {Message}", uri, exception.Message);
            return $"Error: {httpMethod} {uri} failed: {exception.Message}";
        }
    }

    // Adds the "Name: value" header lines to the request, and returns the Content-Type they name; an error text when a line cannot be read.
    private static string? ApplyHeaders(HttpRequestMessage request, string? headers, out string? contentType)
    {
        contentType = null;
        // One "Name: value" per line: easier for a small model to write than a nested object.
        foreach (string line in (headers ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0)
            {
                return $"Error: headers are one \"Name: value\" per line; could not read \"{line}\".";
            }

            string name = line[..colon].Trim();
            string value = line[(colon + 1)..].Trim();
            if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                contentType = value;
            }
            else if (!request.Headers.TryAddWithoutValidation(name, value))
            {
                return $"Error: the header {name} cannot be set on a request.";
            }
        }

        return null;
    }

    // Sets the request body as UTF-8 text, with a Content-Type that is guessed from the body when the headers did not name one.
    private static void ApplyBody(HttpRequestMessage request, string? body, string? contentType)
    {
        if (body is not null)
        {
            contentType ??= body.TrimStart().StartsWith('{') || body.TrimStart().StartsWith('[') ? "application/json" : "text/plain";
            request.Content = new StringContent(body, Encoding.UTF8);
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        }
    }

    private static readonly JsonSerializerOptions PrettyJsonOptions = new() { WriteIndented = true };

    // A JSON body comes back pretty-printed; a body that is not valid JSON is returned as it came.
    private static string PrettyPrintJson(string text, string? mediaType)
    {
        if (mediaType is not null && mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(text);
                text = JsonSerializer.Serialize(document.RootElement, PrettyJsonOptions);
            }
            catch (JsonException)
            {
                // Leave it as it came.
            }
        }

        return text;
    }

    // The status line with the time taken, the main headers, and the body (cut short when it is very long).
    private static string DescribeResponse(HttpResponseMessage response, System.Diagnostics.Stopwatch stopwatch, string text)
    {
        var result = new StringBuilder($"HTTP {(int)response.StatusCode} {response.ReasonPhrase} in {stopwatch.ElapsedMilliseconds} ms\n");
        foreach (string header in new[] { "Content-Type", "Location", "Content-Length" })
        {
            if (response.Content.Headers.TryGetValues(header, out IEnumerable<string>? contentValues) ||
                response.Headers.TryGetValues(header, out contentValues))
            {
                result.Append($"{header}: {string.Join(", ", contentValues)}\n");
            }
        }

        result.Append('\n');
        result.Append(text.Length > MaxResponseCharacters
            ? text[..MaxResponseCharacters] + $"\n\n[body cut at {MaxResponseCharacters} of {text.Length} characters]"
            : text);
        return result.ToString();
    }
}
