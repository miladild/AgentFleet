#pragma warning disable MAAI001

using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed partial class MafContextWindowFitterTests
{
    private static List<ChatMessage> MergedMessages(IReadOnlyList<ChatMessage> fitted, string header) =>
        fitted.Where(m => m.Role == ChatRole.Assistant &&
                          m.Contents.Count == 1 &&
                          m.Contents[0] is TextContent t &&
                          t.Text.StartsWith(header)).ToList();

    // Ten read_file calls, each answered with a 9 000 character file: whole turns that cannot all fit a tight answer.
    private static List<ChatMessage> ReadTurns()
    {
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(0);
        for (int call = 0; call < 10; call++)
        {
            input.Add(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent($"r{call}", "read_file", new Dictionary<string, object?> { ["path"] = $"src/{call}.ts" })]));
            input.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent($"r{call}", new string((char)('a' + call), 9_000))]));
        }

        return input;
    }

    private static int KeptWholeTurns(IReadOnlyList<ChatMessage> fitted) =>
        fitted.Count(message => message.Contents.OfType<FunctionResultContent>().Any(result => result.Result?.ToString()?.Length == 9_000));
}
