using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>Image handling for the fleet's vision machine: restores images from the proxy's markers and strips images and tools for text-only routes.</summary>
internal static class FleetVisionImages
{
    // Matches the marker the Next.js proxy (src/app/api/copilotkit/[[...slug]]/route.ts)
    // repacks an image attachment into, working around the AG-UI hosting library
    // dropping the protocol's native "image" message part during deserialization.
    private static readonly Regex ImageMarker = new(
        @"\[\[FLEET_IMAGE:(?<mime>[\w/+.-]+):(?<data>[A-Za-z0-9+/=]+)\]\]",
        RegexOptions.Compiled);

    // Undoes the Next.js proxy's marker-based repacking (see ImageMarker above),
    // turning the marked text back into real image content the vision model can use.
    /// <summary>Restores the images that the proxy packed into text markers. Messages without a marker are returned as they are.</summary>
    internal static IReadOnlyList<ChatMessage> ReconstructImages(IReadOnlyList<ChatMessage> messages)
    {
        List<ChatMessage>? rebuilt = null;

        for (int messageIndex = 0; messageIndex < messages.Count; messageIndex++)
        {
            ChatMessage message = messages[messageIndex];
            List<AIContent>? newContents = ContentsWithImages(message);
            if (newContents is not null)
            {
                rebuilt ??= new List<ChatMessage>(messages.Take(messageIndex));
                rebuilt.Add(new ChatMessage(message.Role, newContents));
            }
            else
            {
                rebuilt?.Add(message);
            }
        }

        return rebuilt ?? messages;
    }

    // The message's contents with every image marker in its text replaced by the image, or null when it has no marker.
    private static List<AIContent>? ContentsWithImages(ChatMessage message)
    {
        List<AIContent>? newContents = null;

        for (int contentIndex = 0; contentIndex < message.Contents.Count; contentIndex++)
        {
            if (message.Contents[contentIndex] is not TextContent text)
            {
                continue;
            }

            Match match = ImageMarker.Match(text.Text);
            if (!match.Success)
            {
                continue;
            }

            newContents ??= new List<AIContent>(message.Contents);
            ReplaceMarker(newContents, text, match);
        }

        return newContents;
    }

    // The text before the marker (if any) followed by the image the marker names, in place of the text it was found in.
    private static void ReplaceMarker(List<AIContent> contents, TextContent text, Match match)
    {
        string remainingText = ImageMarker.Replace(text.Text, string.Empty).Trim();
        var replacement = new List<AIContent>();
        if (remainingText.Length > 0)
        {
            replacement.Add(new TextContent(remainingText));
        }
        replacement.Add(new DataContent(
            Convert.FromBase64String(match.Groups["data"].Value),
            match.Groups["mime"].Value));

        int indexInContents = contents.IndexOf(text);
        contents.RemoveAt(indexInContents);
        contents.InsertRange(indexInContents, replacement);
    }

    /// <summary>Replaces each image in the messages with the given note text, for a model that cannot read images.</summary>
    internal static IReadOnlyList<ChatMessage> StripImages(IReadOnlyList<ChatMessage> messages, string note)
    {
        if (!messages.Any(ContainsImage))
        {
            return messages;
        }

        return messages
            .Select(message => !ContainsImage(message)
                ? message
                : new ChatMessage(
                    message.Role,
                    message.Contents
                        .Select(content => IsImage(content)
                            ? new TextContent(note)
                            : content)
                        .ToList()))
            .ToList();
    }

    /// <summary>
    /// Returns the options without tools when the target is a vision node, because such a model rejects any request that carries
    /// tools. The original options are not changed.
    /// </summary>
    // Vision models such as qwen2.5vl return HTTP 400 "does not support tools" if the
    // request carries any tools at all - unlike the text specialists, they can't just
    // ignore them. The agent attaches all its tools uniformly via ChatOptions, so this
    // strips them for vision nodes; Clone() shallow-copies collections, so this doesn't
    // touch the shared options object other routes use.
    internal static ChatOptions? StripToolsIfVision(FleetRouteTarget target, ChatOptions? options)
    {
        if (!target.Node.Vision || options is null || options.Tools is null or { Count: 0 })
        {
            return options;
        }

        ChatOptions stripped = options.Clone();
        stripped.Tools = null;
        return stripped;
    }

    /// <summary>True when any content of the message is an image.</summary>
    internal static bool ContainsImage(ChatMessage message) => message.Contents.Any(IsImage);

    private static bool IsImage(AIContent content) =>
        content switch
        {
            DataContent data => data.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true,
            UriContent uri => uri.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true,
            _ => false
        };
}
