using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace AI.SQG.Host;

public static class MarkdownPreviewRenderer
{
    private static readonly Regex InlineCodeRx = new(@"`([^`]+)`", RegexOptions.Compiled);
    private static readonly Regex BoldRx = new(@"\*\*([^*]+)\*\*", RegexOptions.Compiled);
    private static readonly Regex OrderedItemRx = new(@"^\s*(\d+)\.\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex TableSepRx = new(@"^\s*\|?(\s*:?-+:?\s*\|)+\s*:?-+:?\s*\|?\s*$", RegexOptions.Compiled);

    public static string ToHtml(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return "<div class=\"md-preview\"><p class=\"muted\">（尚無內容可預覽）</p></div>";

        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var sb = new StringBuilder();
        sb.AppendLine("<div class=\"md-preview\">");

        var inCode = false;
        var inUl = false;
        var inOl = false;
        var inQuote = false;
        var inTable = false;

        void CloseLists()
        {
            if (inUl) { sb.AppendLine("</ul>"); inUl = false; }
            if (inOl) { sb.AppendLine("</ol>"); inOl = false; }
        }
        void CloseQuote()
        {
            if (inQuote) { sb.AppendLine("</blockquote>"); inQuote = false; }
        }
        void CloseTable()
        {
            if (inTable) { sb.AppendLine("</tbody></table></div>"); inTable = false; }
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var raw = lines[i];
            var trimmed = raw.Trim();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                CloseLists(); CloseQuote(); CloseTable();
                if (!inCode) { sb.AppendLine("<pre class=\"md-code\"><code>"); inCode = true; }
                else { sb.AppendLine("</code></pre>"); inCode = false; }
                continue;
            }
            if (inCode)
            {
                sb.AppendLine(WebUtility.HtmlEncode(raw));
                continue;
            }

            if (string.IsNullOrWhiteSpace(trimmed))
            {
                CloseLists(); CloseQuote(); CloseTable();
                continue;
            }

            // Skip raw HTML details/summary wrappers safely by converting to styled block
            if (trimmed.Equals("<details>", StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("</details>", StringComparison.OrdinalIgnoreCase))
            {
                CloseLists(); CloseQuote(); CloseTable();
                continue;
            }
            if (trimmed.StartsWith("<summary>", StringComparison.OrdinalIgnoreCase)
                && trimmed.EndsWith("</summary>", StringComparison.OrdinalIgnoreCase))
            {
                CloseLists(); CloseQuote(); CloseTable();
                var inner = trimmed[9..^10];
                sb.AppendLine($"<p class=\"md-summary-label\"><strong>{FormatInline(inner)}</strong></p>");
                continue;
            }

            if (trimmed is "---" or "***" or "___")
            {
                CloseLists(); CloseQuote(); CloseTable();
                sb.AppendLine("<hr />");
                continue;
            }

            // Markdown table detection
            if (trimmed.StartsWith('|') && trimmed.EndsWith('|') && trimmed.Count(c => c == '|') >= 2)
            {
                CloseLists(); CloseQuote();
                if (!inTable && i + 1 < lines.Length && TableSepRx.IsMatch(lines[i + 1].Trim()))
                {
                    var headers = SplitCells(trimmed);
                    sb.AppendLine("<div class=\"md-table-wrap\"><table class=\"md-table\"><thead><tr>");
                    foreach (var h in headers) sb.Append("<th>").Append(FormatInline(h)).Append("</th>");
                    sb.AppendLine("</tr></thead><tbody>");
                    inTable = true;
                    i++; // skip separator row
                    continue;
                }
                if (inTable)
                {
                    if (TableSepRx.IsMatch(trimmed)) continue;
                    var cells = SplitCells(trimmed);
                    sb.Append("<tr>");
                    foreach (var cell in cells) sb.Append("<td>").Append(FormatInline(cell)).Append("</td>");
                    sb.AppendLine("</tr>");
                    continue;
                }
            }
            else
            {
                CloseTable();
            }

            if (trimmed.StartsWith("#### ", StringComparison.Ordinal))
            {
                CloseLists(); CloseQuote();
                sb.AppendLine($"<h4>{FormatInline(trimmed[5..])}</h4>");
                continue;
            }
            if (trimmed.StartsWith("### ", StringComparison.Ordinal))
            {
                CloseLists(); CloseQuote();
                sb.AppendLine($"<h3>{FormatInline(trimmed[4..])}</h3>");
                continue;
            }
            if (trimmed.StartsWith("## ", StringComparison.Ordinal))
            {
                CloseLists(); CloseQuote();
                sb.AppendLine($"<h2>{FormatInline(trimmed[3..])}</h2>");
                continue;
            }
            if (trimmed.StartsWith("# ", StringComparison.Ordinal))
            {
                CloseLists(); CloseQuote();
                sb.AppendLine($"<h1>{FormatInline(trimmed[2..])}</h1>");
                continue;
            }

            if (trimmed.StartsWith("> ", StringComparison.Ordinal) || trimmed == ">")
            {
                CloseLists();
                if (!inQuote) { sb.AppendLine("<blockquote>"); inQuote = true; }
                sb.AppendLine($"<p>{FormatInline(trimmed.Length > 2 ? trimmed[2..] : "")}</p>");
                continue;
            }
            else
            {
                CloseQuote();
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                if (inOl) { sb.AppendLine("</ol>"); inOl = false; }
                if (!inUl) { sb.AppendLine("<ul>"); inUl = true; }
                sb.AppendLine($"<li>{FormatInline(trimmed[2..])}</li>");
                continue;
            }

            var olMatch = OrderedItemRx.Match(trimmed);
            if (olMatch.Success)
            {
                if (inUl) { sb.AppendLine("</ul>"); inUl = false; }
                if (!inOl) { sb.AppendLine("<ol>"); inOl = true; }
                sb.AppendLine($"<li>{FormatInline(olMatch.Groups[2].Value)}</li>");
                continue;
            }

            CloseLists();
            sb.AppendLine($"<p>{FormatInline(trimmed)}</p>");
        }

        if (inCode) sb.AppendLine("</code></pre>");
        CloseLists();
        CloseQuote();
        CloseTable();
        sb.AppendLine("</div>");
        return sb.ToString();
    }

    private static string[] SplitCells(string row)
    {
        var inner = row.Trim();
        if (inner.StartsWith('|')) inner = inner[1..];
        if (inner.EndsWith('|')) inner = inner[..^1];
        return inner.Split('|').Select(c => c.Trim()).ToArray();
    }

    private static string FormatInline(string text)
    {
        var enc = WebUtility.HtmlEncode(text);
        enc = InlineCodeRx.Replace(enc, "<code>$1</code>");
        enc = BoldRx.Replace(enc, "<strong>$1</strong>");
        return enc;
    }
}
