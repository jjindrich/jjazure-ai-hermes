using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace JJai.EmailTrigger;

public static partial class HtmlSanitizer
{
    private static readonly HashSet<string> SkipTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "head",
    };

    private static readonly HashSet<string> BlockStartTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "br", "div", "tr", "li", "h1", "h2", "h3", "h4",
    };

    private static readonly HashSet<string> BlockEndTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "tr", "li",
    };

    public static string StripHtml(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        if (!text.Contains('<') && !text.Contains('&'))
            return text.Trim();

        var sb = new StringBuilder(text.Length);
        var skipDepth = 0;
        var pos = 0;

        while (pos < text.Length)
        {
            var lt = text.IndexOf('<', pos);
            if (lt < 0)
            {
                if (skipDepth == 0)
                    sb.Append(text, pos, text.Length - pos);
                break;
            }

            if (lt > pos && skipDepth == 0)
                sb.Append(text, pos, lt - pos);

            if (lt + 3 < text.Length && text.AsSpan(lt, 4).SequenceEqual("<!--"))
            {
                var commentEnd = text.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                pos = commentEnd >= 0 ? commentEnd + 3 : text.Length;
                continue;
            }

            var gt = text.IndexOf('>', lt + 1);
            if (gt < 0)
            {
                if (skipDepth == 0)
                    sb.Append(text, lt, text.Length - lt);
                break;
            }

            var tagBody = text.AsSpan(lt + 1, gt - lt - 1).Trim();
            if (!tagBody.IsEmpty && tagBody[0] != '!')
            {
                var isClosing = tagBody[0] == '/';
                var nameSpan = isClosing ? tagBody[1..].TrimStart() : tagBody;
                var nameLen = 0;
                while (nameLen < nameSpan.Length && (char.IsLetterOrDigit(nameSpan[nameLen]) || nameSpan[nameLen] == '-'))
                    nameLen++;

                var tagName = nameSpan[..nameLen].ToString();
                var isSelfClosing = !isClosing && tagBody[^1] == '/';

                if (isClosing)
                {
                    if (SkipTags.Contains(tagName) && skipDepth > 0)
                        skipDepth--;
                    else if (skipDepth == 0 && BlockEndTags.Contains(tagName))
                        sb.Append('\n');
                }
                else
                {
                    if (SkipTags.Contains(tagName) && !isSelfClosing)
                        skipDepth++;
                    else if (skipDepth == 0 && BlockStartTags.Contains(tagName))
                        sb.Append('\n');
                }
            }

            pos = gt + 1;
        }

        var decoded = WebUtility.HtmlDecode(sb.ToString());
        var normalizedLines = decoded
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n')
            .Select(line => HorizontalWhitespace().Replace(line, " ").Trim())
            .Where(line => line.Length > 0);

        var cleaned = string.Join('\n', normalizedLines);
        return ExcessNewlines().Replace(cleaned, "\n\n").Trim();
    }

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex HorizontalWhitespace();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ExcessNewlines();
}
