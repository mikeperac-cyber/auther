using System.Text;
using System.Text.RegularExpressions;

namespace Auther.Core.OneBrain;

/// <summary>Splits a reply into short step bubbles: sentences, paragraphs and list items; code blocks stay whole.</summary>
public static partial class ReplyChunker
{
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
        { "e.g.", "i.e.", "etc.", "vs.", "mr.", "mrs.", "ms.", "dr.", "st.", "no.", "approx." };

    [GeneratedRegex(@"^\s*(\d+[.)]|[-*•])\s")] private static partial Regex ListItem();
    [GeneratedRegex(@"[.!?]+\s+(?=[A-Z0-9])")] private static partial Regex SentenceEnd();

    public static IReadOnlyList<string> Split(string reply, int maxChunks = 8)
    {
        var chunks = new List<string>();
        var para = new StringBuilder();
        void FlushParagraph()
        {
            if (para.Length > 0) chunks.AddRange(Sentences(para.ToString().Trim()));
            para.Clear();
        }

        var lines = (reply ?? string.Empty).Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph();
                var block = new StringBuilder(line);
                while (++i < lines.Length)
                {
                    block.Append('\n').Append(lines[i]);
                    if (lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal)) break;
                }
                chunks.Add(block.ToString());
            }
            else if (string.IsNullOrWhiteSpace(line)) FlushParagraph();
            else if (ListItem().IsMatch(line)) { FlushParagraph(); chunks.Add(line.Trim()); }
            else para.Append(para.Length > 0 ? " " : "").Append(line.Trim());
        }
        FlushParagraph();

        if (maxChunks < 1 || chunks.Count <= maxChunks) return chunks;
        var capped = chunks.Take(maxChunks - 1).ToList();
        capped.Add(string.Join(" ", chunks.Skip(maxChunks - 1)));
        return capped;
    }

    private static IEnumerable<string> Sentences(string text)
    {
        var start = 0;
        foreach (Match m in SentenceEnd().Matches(text))
        {
            var end = m.Index + m.Value.TrimEnd().Length;
            var wordStart = text.LastIndexOfAny([' ', '\t', '('], m.Index) + 1;
            if (Abbreviations.Contains(text[wordStart..end])) continue;
            yield return text[start..end].Trim();
            start = m.Index + m.Length;
        }
        if (start < text.Length) yield return text[start..].Trim();
    }
}
