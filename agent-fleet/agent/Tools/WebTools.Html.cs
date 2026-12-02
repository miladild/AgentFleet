using System.Net;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace AgentFleet;

/// <summary>
/// Turns an HTML page into readable text for the model by parsing it and selecting the nodes that carry text.
/// </summary>
internal static partial class WebTools
{
    private static string HtmlToReadableText(string html)
    {
        HtmlDocument doc = ParseHtml(html);
        foreach (HtmlNode node in SelectNodes(doc, "//script|//style|//nav|//footer|//noscript|//header"))
        {
            node.Remove();
        }

        string text = WebUtility.HtmlDecode(doc.DocumentNode.InnerText);
        text = Regex.Replace(text, @"[ \t]+", " ");
        text = Regex.Replace(text, @"[ \t]*\n[ \t]*", "\n");
        return Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
    }

    private static HtmlDocument ParseHtml(string html)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        return doc;
    }

    private static List<HtmlNode> SelectNodes(HtmlDocument doc, string xpath) =>
        (doc.DocumentNode.SelectNodes(xpath) ?? Enumerable.Empty<HtmlNode>()).ToList();
}
