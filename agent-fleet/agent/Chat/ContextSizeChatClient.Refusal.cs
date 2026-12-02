using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Builds the retry sent after the server refuses a prompt as longer than its window: the same prompt with the
/// largest window, or a shorter prompt cut to fit. The result is null when nothing more can be cut.
/// </summary>
internal sealed partial class ContextSizeChatClient
{
    // What to send after a refusal: the same prompt with the machine's largest window, or, when that was already asked for, a
    // shorter prompt, at most what is left beside an answer and always shorter than the one refused. Null when nothing can go.
    private async Task<Sized?> SmallerAsync(Sized refused, Exception refusal, CancellationToken cancellationToken)
    {
        if (!refused.Chosen || refused.Estimate <= 0)
        {
            return null;
        }

        int? counted = RefusedSize(refusal);
        LearnFromRefusal(refused, counted);
        if (refused.Size < refused.Ceiling)
        {
            return WithCeilingWindow(refused);
        }

        return await ShorterThanRefusedAsync(refused, counted is not null, cancellationToken);
    }

    // The prompt was longer than its window. A count says by how much; without one all that is known is that it was at least
    // a little longer than the window, which may raise the scale and never lowers it.
    private void LearnFromRefusal(Sized refused, int? counted)
    {
        double atLeast = (double)refused.Size / refused.Estimate * 1.05;
        if (counted is { } tokens)
        {
            Learn((double)tokens / refused.Estimate);
        }
        else if (atLeast * CountMargin > Scale)
        {
            Learn(atLeast);
        }
    }

    private Sized WithCeilingWindow(Sized refused)
    {
        ChatOptions wider = refused.Options.Clone();
        wider.AdditionalProperties!["num_ctx"] = refused.Ceiling;
        lock (_gate)
        {
            _kept = refused.Ceiling;
            _keptUntil = DateTimeOffset.UtcNow + KeepSize;
        }

        logger.LogInformation("{Model} refused a prompt as longer than its {Size}-token window: sending it again with {Ceiling} tokens.",
            model, refused.Size, refused.Ceiling);
        return refused with { Options = wider, Size = refused.Ceiling };
    }

    // A first refusal with a count says how far to go; without one, or after a cut that was not enough, a quarter goes, so
    // that a few tries are enough.
    private async Task<Sized?> ShorterThanRefusedAsync(Sized refused, bool counted, CancellationToken cancellationToken)
    {
        double scale = Scale;
        double atMost = refused.Estimate * (!counted || refused.Cut ? 0.75 : 0.9);
        int target = (int)Math.Min(atMost, Math.Max(0, refused.Ceiling - MaxAnswerTokens) / scale);
        IReadOnlyList<ChatMessage> fitted = await _fitter.FitAsync(refused.Messages, refused.Options, (int)(target * scale), scale, cancellationToken);
        fitted = CutToFit(fitted, refused.Options, target);
        int estimate = EstimateTokens(fitted, refused.Options);
        if (estimate >= refused.Estimate)
        {
            return null;
        }

        logger.LogWarning(
            "{Model} refused a prompt of about {Before} estimated tokens as longer than its {Size}-token window: sending it again at about " +
            "{After}, with older turns left out and the middle of its longest parts removed.", model, refused.Estimate, refused.Size, estimate);
        return refused with { Messages = fitted, Estimate = estimate, FollowedShortening = true, Cut = true };
    }

    private static bool CutLongest(List<ChatMessage> messages, Func<int, bool> allowed, int excess)
    {
        (int Message, int Content, string Text) longest = LongestCuttableText(messages, allowed);
        if (longest.Message < 0)
        {
            return false;
        }

        string shorter = CutMiddle(longest.Text, excess);
        ChatMessage message = messages[longest.Message];
        List<AIContent> contents = [.. message.Contents];
        contents[longest.Content] = contents[longest.Content] is FunctionResultContent answered
            ? new FunctionResultContent(answered.CallId, shorter)
            : new TextContent(shorter);
        messages[longest.Message] = new ChatMessage(message.Role, contents)
        {
            AuthorName = message.AuthorName,
            MessageId = message.MessageId,
            AdditionalProperties = message.AdditionalProperties
        };
        return true;
    }

    private static (int Message, int Content, string Text) LongestCuttableText(List<ChatMessage> messages, Func<int, bool> allowed)
    {
        (int Message, int Content, string Text) longest = (-1, -1, string.Empty);
        for (int index = 0; index < messages.Count; index++)
        {
            if (!allowed(index) || messages[index].Role == ChatRole.System)
            {
                continue;
            }

            for (int part = 0; part < messages[index].Contents.Count; part++)
            {
                string? text = TextOf(messages[index].Contents[part]);
                if (text is not null && text.Length > ShortestCut && text.Length > longest.Text.Length)
                {
                    longest = (index, part, text);
                }
            }
        }

        return longest;
    }

    private static string? TextOf(AIContent content) => content switch
    {
        TextContent text => text.Text,
        FunctionResultContent result => result.Result?.ToString(),
        _ => null
    };

    // Only as much as is needed, and never more than half at once. The start says what the text is, the end how it came out.
    private static string CutMiddle(string text, int excess)
    {
        int keep = Math.Max(ShortestCut / 2, Math.Max(text.Length / 2, text.Length - excess - 200));
        int head = keep * 2 / 3;
        return $"{text[..head]}\n{RemovedMarker}\n{text[^(keep - head)..]}";
    }
}
