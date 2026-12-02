using Microsoft.Extensions.Logging.Abstractions;
using System.Net;

namespace AgentFleet.Tests;

public sealed partial class WebFetchTests : IDisposable
{
    private readonly string _directory = ScratchPaths.Unique("fleet-webfetch-tests-");

    public WebFetchTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static FleetConfig Config(
        IReadOnlyList<string>? allowedHosts = null,
        string nodeUrl = "http://192.0.2.80:11434/v1") =>
        new(
            "triage",
            "conservative",
            false,
            [new FleetNodeConfig("hub", nodeUrl, "model", "local", FleetTiers.Heavy, Fallback: true)],
            new Dictionary<string, FleetToolConfig>(StringComparer.Ordinal)
            {
                ["webFetch"] = new(true, allowedHosts)
            });

    private static Task<string> Fetch(
        string url,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        Func<Uri, IReadOnlyList<IPAddress>, HttpMessageHandler> handlerFactory,
        IReadOnlyList<string>? allowedHosts = null,
        string nodeUrl = "http://192.0.2.80:11434/v1") =>
        WebTools.FetchUrlAsync(url, new WebFetchDependencies(Config(allowedHosts, nodeUrl), NullLogger.Instance, resolve, handlerFactory), CancellationToken.None);

    private sealed class CountingStream : Stream
    {
        private readonly int _length;
        private int _remaining;

        public CountingStream(int length)
        {
            _length = length;
            _remaining = length;
        }

        public int BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = Math.Min(count, _remaining);
            Array.Fill(buffer, (byte)'a', offset, read);
            _remaining -= read;
            BytesRead += read;
            return read;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = Math.Min(buffer.Length, _remaining);
            buffer.Span[..read].Fill((byte)'a');
            _remaining -= read;
            BytesRead += read;
            return ValueTask.FromResult(read);
        }
    }

    private static HttpResponseMessage Ok(string body = "readable page") => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body)
    };

    private static string Refusal(string host) =>
        $"web_fetch only reads public internet addresses; {host} is on this computer or the local network.";
}
