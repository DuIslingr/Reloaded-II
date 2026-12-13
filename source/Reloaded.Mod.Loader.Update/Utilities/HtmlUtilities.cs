#pragma warning disable CS1591

namespace Reloaded.Mod.Loader.Update.Utilities;

/// <summary>
/// Old samples from HtmlAgilityPack
/// </summary>
public static class HtmlUtilities
{
    /// <summary>
    /// Converts HTML to plain text / strips tags.
    /// </summary>
    /// <param name="html">The HTML.</param>
    /// <returns></returns>
    public static string ConvertToPlainText(string? html)
    {
        if (string.IsNullOrEmpty(html))
            return "";

        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        var sw = new PlainTextWriter();
        ConvertTo(doc.DocumentNode, sw);
        sw.Flush();
        return sw.ToString();
    }


    /// <summary>
    /// Count the words.
    /// The content has to be converted to plain text before (using ConvertToPlainText).
    /// </summary>
    /// <param name="plainText">The plain text.</param>
    /// <returns></returns>
    public static int CountWords(string plainText)
    {
        return !String.IsNullOrEmpty(plainText) ? plainText.Split(' ', '\n').Length : 0;
    }


    public static string Cut(string text, int length)
    {
        if (!String.IsNullOrEmpty(text) && text.Length > length)
        {
            text = text.Substring(0, length - 4) + " ...";
        }
        return text;
    }


    private static void ConvertContentTo(HtmlNode node, TextWriter outText)
    {
        foreach (HtmlNode subnode in node.ChildNodes)
        {
            ConvertTo(subnode, outText);
        }
    }


    /// <summary>Output of <see cref="ConvertToPlainText"/>; remembers whitespace not written yet.</summary>
    private sealed class PlainTextWriter : StringWriter
    {
        public bool PendingSpace;
    }

    private static void ConvertTo(HtmlNode node, TextWriter outText)
    {
        string html;
        switch (node.NodeType)
        {
            case HtmlNodeType.Comment:
                // don't output comments
                break;

            case HtmlNodeType.Document:
                ConvertContentTo(node, outText);
                break;

            case HtmlNodeType.Text:
                // script and style must not be output
                string parentName = node.ParentNode.Name;
                if ((parentName == "script") || (parentName == "style"))
                    break;

                // get text
                html = ((HtmlTextNode)node).Text;

                // is it in fact a special closing node output as text?
                if (HtmlNode.IsOverlappedClosingElement(html))
                    break;

                // check the text is meaningful and not a bunch of whitespaces
                if (html.Trim().Length > 0)
                {
                    if (outText is PlainTextWriter { PendingSpace: true } pending)
                    {
                        pending.PendingSpace = false;
                        var written = pending.GetStringBuilder();
                        if (written.Length > 0 && !char.IsWhiteSpace(written[^1]))
                            outText.Write(' ');
                    }

                    outText.Write(HtmlEntity.DeEntitize(html));
                }
                else if (html.Length > 0 && outText is PlainTextWriter writer)
                {
                    // Whitespace between inline elements ('<b>a</b> <i>b</i>') separates words; keep one space,
                    // but only once more text follows, so nothing is added at the end or before an empty element.
                    writer.PendingSpace = true;
                }
                break;

            case HtmlNodeType.Element:
                switch (node.Name)
                {
                    case "p":
                        // treat paragraphs as crlf
                        outText.Write("\r\n");
                        if (outText is PlainTextWriter paragraph) paragraph.PendingSpace = false;
                        break;
                    case "br":
                        outText.Write("\r\n");
                        if (outText is PlainTextWriter lineBreak) lineBreak.PendingSpace = false;
                        break;
                }

                if (node.HasChildNodes)
                {
                    ConvertContentTo(node, outText);
                }
                break;
        }
    }
}