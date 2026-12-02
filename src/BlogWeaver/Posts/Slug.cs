using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BlogWeaver.Posts;

public static partial class Slug
{
    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonSlug();

    /// <summary>Same rules as the blog's scripts/new-post.mjs, so both tools name files alike.</summary>
    public static string From(string title)
    {
        var decomposed = title.Normalize(NormalizationForm.FormKD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (c is '’' or '\'') continue;
            sb.Append(c);
        }
        return NonSlug().Replace(sb.ToString().ToLowerInvariant(), "-").Trim('-');
    }
}
