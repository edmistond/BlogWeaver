using System.Text;
using System.Text.RegularExpressions;

namespace BlogWeaver.Posts;

/// <param name="Text">The rewritten markdown. Equal to the input when nothing needed to change.</param>
/// <param name="Count">How many footnotes were numbered.</param>
/// <param name="Warnings">Things the writer should look at: missing, unused or repeated footnotes.</param>
public sealed record FootnoteResult(string Text, int Count, IReadOnlyList<string> Warnings);

public static partial class Footnotes
{
    [GeneratedRegex(@"^ {0,3}\[\^([^\]\s]+)\]:")]
    private static partial Regex DefinitionStart();

    [GeneratedRegex(@"\[\^([^\]\s]+)\]")]
    private static partial Regex Reference();

    [GeneratedRegex(@"^\s*(`{3,}|~{3,})")]
    private static partial Regex Fence();

    private readonly record struct Line(string Text, bool Code);

    private sealed class Definition(string label)
    {
        public string Label { get; } = label;
        public List<Line> Lines { get; } = [];
        /// <summary>The next definition started on the very next line, with no blank line between.</summary>
        public bool Tight { get; set; }
    }

    /// <summary>
    /// Numbers footnotes 1, 2, 3… in the order they are first referenced, and moves the footnote
    /// text to the end of the document in that order. Every reference is read once from the original
    /// and written once through a single old-to-new map, so swapping numbers cannot collide.
    /// Text inside code fences and inline code is left alone.
    /// </summary>
    public static FootnoteResult Renumber(string text)
    {
        var newLine = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

        // ---- Separate footnote text from everything else ----
        var body = new List<Line>();
        var definitions = new List<Definition>();
        Definition? current = null;
        string? fence = null;
        var lastWasDefinition = false;
        var gap = false;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var wasInFence = fence is not null;
            var code = wasInFence;
            var fenceMatch = Fence().Match(line);
            if (wasInFence)
            {
                var marker = fenceMatch.Success ? fenceMatch.Groups[1].Value : "";
                if (marker.Length >= fence!.Length && marker[0] == fence[0] && line.Trim().Length == marker.Length) fence = null;
            }
            else if (fenceMatch.Success)
            {
                fence = fenceMatch.Groups[1].Value;
                code = true;
            }

            bool toDefinition;
            if (wasInFence)
            {
                toDefinition = lastWasDefinition;
            }
            else if (!code && DefinitionStart().Match(line) is { Success: true } start)
            {
                if (current is { Lines.Count: > 0 } && !string.IsNullOrWhiteSpace(current.Lines[^1].Text)) current.Tight = true;
                current = new Definition(start.Groups[1].Value);
                definitions.Add(current);
                toDefinition = true;
            }
            else
            {
                toDefinition = current is not null && Continues(current, lines, i, code);
            }

            if (toDefinition)
            {
                current!.Lines.Add(new Line(line, code));
                gap = true;
            }
            else
            {
                current = null;
                var blank = string.IsNullOrWhiteSpace(line);
                // Taking a footnote out of the middle would otherwise leave two blank lines behind.
                if (!(gap && blank && body.Count > 0 && string.IsNullOrWhiteSpace(body[^1].Text))) body.Add(new Line(line, code));
                gap = false;
            }
            lastWasDefinition = toDefinition;
        }

        // ---- Number labels in order of first reference ----
        var numbers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        var byLabel = definitions.ToLookup(d => d.Label, StringComparer.OrdinalIgnoreCase);

        void Assign(string label)
        {
            if (numbers.TryAdd(label, numbers.Count + 1)) order.Add(label);
        }

        void Visit(IEnumerable<Line> source, int firstLineStart = 0)
        {
            var startAt = firstLineStart;
            foreach (var line in source)
            {
                if (!line.Code)
                {
                    foreach (var m in References(line.Text, startAt)) Assign(m.Groups[1].Value);
                }
                startAt = 0;
            }
        }

        // Footnotes referenced only from inside other footnotes are numbered after the body's.
        var visited = 0;
        void VisitDefinitions()
        {
            while (visited < order.Count)
            {
                foreach (var d in byLabel[order[visited++]]) Visit(d.Lines, MarkerLength(d));
            }
        }

        Visit(body);
        VisitDefinitions();
        var referenced = order.Count;
        foreach (var d in definitions)
        {
            if (numbers.ContainsKey(d.Label)) continue;
            Assign(d.Label);
            VisitDefinitions();
        }

        if (numbers.Count == 0) return new FootnoteResult(text, 0, []);

        var warnings = new List<string>();
        for (var n = 1; n <= order.Count; n++)
        {
            var label = order[n - 1];
            var was = label == n.ToString() ? "" : $" (was [^{label}])";
            var count = byLabel[label].Count();
            if (count == 0) warnings.Add($"[^{n}]{was} has no footnote text.");
            else if (n > referenced) warnings.Add($"Footnote {n}{was} is never referenced.");
            if (count > 1) warnings.Add($"Footnote {n}{was} is written more than once.");
        }

        // ---- Write it back out ----
        string Rewrite(Line line, int startAt = 0)
        {
            if (line.Code) return line.Text;
            var sb = new StringBuilder();
            var at = 0;
            foreach (var m in References(line.Text, startAt))
            {
                sb.Append(line.Text, at, m.Index - at).Append("[^").Append(numbers[m.Groups[1].Value]).Append(']');
                at = m.Index + m.Length;
            }
            return sb.Append(line.Text, at, line.Text.Length - at).ToString();
        }

        var bodyOut = body.Select(l => Rewrite(l)).ToList();
        if (definitions.Count == 0) return new FootnoteResult(string.Join(newLine, bodyOut), numbers.Count, warnings);

        var endsWithNewLine = lines[^1].Length == 0;
        while (bodyOut.Count > 0 && string.IsNullOrWhiteSpace(bodyOut[^1])) bodyOut.RemoveAt(bodyOut.Count - 1);

        var blocks = new List<string>();
        foreach (var d in definitions.OrderBy(d => numbers[d.Label]))
        {
            var first = d.Lines[0];
            var marker = DefinitionStart().Match(first.Text);
            var label = marker.Groups[1];
            var block = new List<string>
            {
                first.Text[..label.Index] + numbers[d.Label] + "]:" + Rewrite(first, marker.Length)[marker.Length..],
            };
            block.AddRange(d.Lines.Skip(1).Select(l => Rewrite(l)));
            while (string.IsNullOrWhiteSpace(block[^1])) block.RemoveAt(block.Count - 1);
            blocks.Add(string.Join(newLine, block));
        }

        // Keep the writer's spacing: footnotes on consecutive lines stay that way.
        var between = definitions.Any(d => d.Tight) ? newLine : newLine + newLine;
        var result = new StringBuilder();
        if (bodyOut.Count > 0) result.Append(string.Join(newLine, bodyOut)).Append(newLine).Append(newLine);
        result.Append(string.Join(between, blocks));
        if (endsWithNewLine) result.Append(newLine);
        return new FootnoteResult(result.ToString(), numbers.Count, warnings);
    }

    private static int MarkerLength(Definition d) => DefinitionStart().Match(d.Lines[0].Text).Length;

    /// <summary>Whether a line after a footnote's first line still belongs to that footnote.</summary>
    private static bool Continues(Definition current, string[] lines, int i, bool code)
    {
        var line = lines[i];
        if (string.IsNullOrWhiteSpace(line))
        {
            // A blank line only continues the footnote if indented text follows it.
            for (var j = i + 1; j < lines.Length; j++)
            {
                if (!string.IsNullOrWhiteSpace(lines[j])) return Indented(lines[j]);
            }
            return false;
        }
        if (Indented(line)) return true;
        // A hard-wrapped footnote: unindented text directly under it, as markdown allows.
        var previous = current.Lines[^1];
        return !code && !previous.Code && !string.IsNullOrWhiteSpace(previous.Text) && !line.StartsWith('#');
    }

    private static bool Indented(string line) => line.StartsWith("    ") || line.StartsWith('\t');

    /// <summary>Footnote references on a line, skipping escaped ones and those inside inline code.</summary>
    private static IEnumerable<Match> References(string line, int startAt)
    {
        if (startAt >= line.Length || !line.Contains("[^")) yield break;
        var spans = CodeSpans(line);
        foreach (Match m in Reference().Matches(line, startAt))
        {
            if (m.Index > 0 && line[m.Index - 1] == '\\') continue;
            if (spans.Any(s => m.Index >= s.From && m.Index < s.To)) continue;
            yield return m;
        }
    }

    private static List<(int From, int To)> CodeSpans(string line)
    {
        var spans = new List<(int, int)>();
        var i = 0;
        while (i < line.Length)
        {
            if (line[i] != '`') { i++; continue; }
            var open = RunLength(line, i);
            var close = -1;
            for (var j = i + open; j < line.Length; j++)
            {
                if (line[j] != '`') continue;
                var run = RunLength(line, j);
                if (run == open) { close = j + run; break; }
                j += run - 1;
            }
            if (close < 0) { i += open; continue; }
            spans.Add((i, close));
            i = close;
        }
        return spans;
    }

    private static int RunLength(string line, int at)
    {
        var n = 0;
        while (at + n < line.Length && line[at + n] == '`') n++;
        return n;
    }
}
