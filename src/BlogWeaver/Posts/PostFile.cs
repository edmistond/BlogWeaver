using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.Serialization;

namespace BlogWeaver.Posts;

public sealed record PostFields(string Title, string? Date, string? Summary, IReadOnlyList<string> Tags, string? Permalink);

public sealed record ParsedPost(PostFields Fields, string RawFrontmatter, string BodySeparator, string Body, string NewLine);

/// <summary>
/// Reads and writes Astro post files (YAML frontmatter + markdown body).
///
/// The goal is a minimal git diff: importing a file and exporting it untouched gives back the
/// same bytes. Frontmatter is therefore kept as its original text. On export each known key is
/// re-emitted verbatim unless its value actually changed, and keys this app does not know about
/// pass straight through.
/// </summary>
public static partial class PostFile
{
    private static readonly string[] KnownKeys = ["title", "date", "summary", "tags", "permalink"];

    private static readonly JsonSerializerOptions QuoteOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly IDeserializer Yaml = new DeserializerBuilder().Build();

    [GeneratedRegex(@"^([A-Za-z_][A-Za-z0-9_-]*):(?:[ \t]|$)")]
    private static partial Regex KeyLine();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]*$")]
    private static partial Regex PlainTag();

    [GeneratedRegex(@"^[A-Za-z0-9/][A-Za-z0-9_./-]*$")]
    private static partial Regex PlainPath();

    [GeneratedRegex(@"^(true|false|yes|no|on|off|null|~|[-+.]?\d.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex YamlSpecial();

    public static ParsedPost Parse(string text)
    {
        var newLine = text.Contains("\r\n") ? "\r\n" : "\n";
        var t = text.Replace("\r\n", "\n");
        if (t.StartsWith('﻿')) t = t[1..];

        var raw = "";
        var rest = t;
        if (t.StartsWith("---\n"))
        {
            var pos = 4;
            while (pos <= t.Length)
            {
                var end = t.IndexOf('\n', pos);
                var line = end < 0 ? t[pos..] : t[pos..end];
                if (line.TrimEnd() == "---")
                {
                    raw = t[4..pos];
                    rest = end < 0 ? "" : t[(end + 1)..];
                    break;
                }
                if (end < 0) break;
                pos = end + 1;
            }
        }

        var bodyStart = 0;
        while (bodyStart < rest.Length && rest[bodyStart] == '\n') bodyStart++;
        var separator = rest[..bodyStart];
        var body = rest[bodyStart..];

        var values = new Dictionary<string, object?>();
        foreach (var entry in SplitEntries(raw))
        {
            if (entry.Key is not null && KnownKeys.Contains(entry.Key)) values[entry.Key] = ReadValue(entry);
        }

        var fields = new PostFields(
            Scalar(values.GetValueOrDefault("title")) ?? "",
            Scalar(values.GetValueOrDefault("date")),
            Scalar(values.GetValueOrDefault("summary")),
            List(values.GetValueOrDefault("tags")),
            Scalar(values.GetValueOrDefault("permalink")));

        return new ParsedPost(fields, raw, separator, body, newLine);
    }

    public static string Render(PostFields fields, string rawFrontmatter, string bodySeparator, string body, string newLine = "\n")
    {
        var wanted = new Dictionary<string, object?>
        {
            ["title"] = fields.Title,
            ["date"] = fields.Date,
            ["summary"] = fields.Summary,
            ["tags"] = fields.Tags,
            ["permalink"] = fields.Permalink,
        };

        var sb = new StringBuilder("---\n");
        var seen = new HashSet<string>();
        foreach (var entry in SplitEntries(rawFrontmatter.Replace("\r\n", "\n")))
        {
            if (entry.Key is null || !wanted.TryGetValue(entry.Key, out var value))
            {
                sb.Append(entry.Raw);
                continue;
            }

            seen.Add(entry.Key);
            if (SameValue(ReadValue(entry), value)) sb.Append(entry.Raw);
            else if (!IsEmpty(value)) sb.Append(Format(entry.Key, value!));
            // else: the value was cleared, so the line is dropped.
        }

        if (sb.Length > 4 && sb[^1] != '\n') sb.Append('\n');

        foreach (var key in KnownKeys)
        {
            if (seen.Contains(key)) continue;
            var value = wanted[key];
            if (key == "title" || !IsEmpty(value)) sb.Append(Format(key, value ?? ""));
        }

        sb.Append("---\n");
        sb.Append(bodySeparator);
        sb.Append(body.Replace("\r\n", "\n"));

        return newLine == "\n" ? sb.ToString() : sb.ToString().Replace("\n", newLine);
    }

    public static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static int CountWords(string body) =>
        body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetterOrDigit));

    private sealed record Entry(string? Key, string Raw);

    /// <summary>Splits frontmatter into top-level entries; continuation lines stay with their key.</summary>
    private static List<Entry> SplitEntries(string raw)
    {
        var entries = new List<Entry>();
        string? key = null;
        var current = new StringBuilder();

        void Flush()
        {
            if (current.Length > 0) entries.Add(new Entry(key, current.ToString()));
            current.Clear();
        }

        var pos = 0;
        while (pos < raw.Length)
        {
            var end = raw.IndexOf('\n', pos);
            var line = end < 0 ? raw[pos..] : raw[pos..(end + 1)];
            pos += line.Length;

            var match = KeyLine().Match(line.TrimEnd('\n'));
            if (match.Success)
            {
                Flush();
                key = match.Groups[1].Value;
            }
            current.Append(line);
        }
        Flush();
        return entries;
    }

    private static object? ReadValue(Entry entry)
    {
        try
        {
            var map = Yaml.Deserialize<Dictionary<string, object?>>(entry.Raw);
            return map is not null && entry.Key is not null ? map.GetValueOrDefault(entry.Key) : null;
        }
        catch (YamlDotNet.Core.YamlException)
        {
            return null;
        }
    }

    private static string? Scalar(object? value) => value switch
    {
        null => null,
        string s => s,
        IEnumerable<object> => null,
        _ => value.ToString(),
    };

    private static IReadOnlyList<string> List(object? value) => value switch
    {
        null => [],
        string s => string.IsNullOrWhiteSpace(s) ? [] : [s],
        IEnumerable<object> items => items.Select(i => i?.ToString() ?? "").Where(i => i.Length > 0).ToList(),
        _ => [value.ToString() ?? ""],
    };

    private static bool IsEmpty(object? value) => value switch
    {
        null => true,
        string s => s.Length == 0,
        IReadOnlyList<string> list => list.Count == 0,
        _ => false,
    };

    private static bool SameValue(object? original, object? wanted) => wanted switch
    {
        IReadOnlyList<string> list => List(original).SequenceEqual(list),
        _ => (Scalar(original) ?? "") == (wanted as string ?? ""),
    };

    private static string Format(string key, object value) => key switch
    {
        "tags" => $"tags: [{string.Join(", ", ((IReadOnlyList<string>)value).Select(FormatTag))}]\n",
        "date" => $"date: {value}\n",
        "permalink" => $"permalink: {FormatPath((string)value)}\n",
        _ => $"{key}: {Quote((string)value)}\n",
    };

    private static string FormatTag(string tag) =>
        PlainTag().IsMatch(tag) && !YamlSpecial().IsMatch(tag) ? tag : Quote(tag);

    private static string FormatPath(string path) => PlainPath().IsMatch(path) ? path : Quote(path);

    private static string Quote(string value) => JsonSerializer.Serialize(value, QuoteOptions);
}
