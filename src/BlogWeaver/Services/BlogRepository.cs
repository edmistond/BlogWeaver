using System.Text;
using BlogWeaver.Configuration;
using BlogWeaver.Domain;
using BlogWeaver.Posts;
using Microsoft.Extensions.Options;

namespace BlogWeaver.Services;

public sealed record RepoPost(string RelativePath, string Title, string? Date, IReadOnlyList<string> Tags, string Hash);

public sealed record ExportTarget(string FullPath, bool Exists, bool InsideRepo, bool IsDraftSource, string? CurrentHash);

/// <summary>File access to the blog checkout. All paths handed out are repo-relative with forward slashes.</summary>
public sealed class BlogRepository(IOptions<BlogOptions> options)
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private readonly BlogOptions _options = options.Value;

    public bool IsConfigured => _options.IsConfigured;
    public bool Exists => IsConfigured && Directory.Exists(_options.ContentRoot);
    public string RepoRoot => _options.ResolvedRepoRoot;
    public string ContentRoot => _options.ContentRoot;

    public List<RepoPost> ListPosts()
    {
        if (!Exists) return [];
        var posts = new List<RepoPost>();
        foreach (var file in Directory.EnumerateFiles(ContentRoot, "*.md", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            var parsed = PostFile.Parse(text);
            posts.Add(new RepoPost(ToStoredPath(file), parsed.Fields.Title, parsed.Fields.Date, parsed.Fields.Tags, PostFile.Hash(text)));
        }
        return posts.OrderByDescending(p => p.Date ?? "", StringComparer.Ordinal).ThenBy(p => p.RelativePath).ToList();
    }

    /// <summary>Reads the file a draft is linked to. Null when there is no link or the file is gone.</summary>
    public string? ReadSource(string? storedPath)
    {
        if (string.IsNullOrEmpty(storedPath)) return null;
        var full = ToFullPath(storedPath);
        return File.Exists(full) ? File.ReadAllText(full) : null;
    }

    public string? HashSource(string? storedPath) => ReadSource(storedPath) is { } text ? PostFile.Hash(text) : null;

    /// <summary>The path a draft would be written to by default.</summary>
    public string SuggestPath(Draft draft)
    {
        if (!string.IsNullOrEmpty(draft.SourcePath)) return ToFullPath(draft.SourcePath);
        if (!IsConfigured) return "";

        var year = draft.Date is { Length: >= 4 } d && d[..4].All(char.IsAsciiDigit) ? d[..4] : DateTime.Now.Year.ToString();
        var slug = string.IsNullOrWhiteSpace(draft.Slug) ? Slug.From(draft.Title) : draft.Slug;
        return Path.Combine(ContentRoot, year, $"{(slug.Length > 0 ? slug : "untitled")}.md");
    }

    public ExportTarget Inspect(string path, Draft draft)
    {
        var full = PathHelper.Expand(path);
        var exists = File.Exists(full);
        var isSource = !string.IsNullOrEmpty(draft.SourcePath)
            && string.Equals(ToFullPath(draft.SourcePath), full, PathComparison);
        return new ExportTarget(full, exists, IsConfigured && PathHelper.IsUnder(full, RepoRoot), isSource,
            exists ? PostFile.Hash(File.ReadAllText(full)) : null);
    }

    /// <summary>Writes a post file and returns the hash of what was written.</summary>
    public string Write(string fullPath, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var temp = fullPath + ".blogweaver-tmp";
        File.WriteAllText(temp, text, Utf8NoBom);
        File.Move(temp, fullPath, overwrite: true);
        return PostFile.Hash(text);
    }

    public string ToStoredPath(string fullPath)
    {
        var full = Path.GetFullPath(fullPath);
        return IsConfigured && PathHelper.IsUnder(full, RepoRoot)
            ? Path.GetRelativePath(RepoRoot, full).Replace('\\', '/')
            : full;
    }

    public string ToFullPath(string storedPath) =>
        Path.IsPathRooted(storedPath) || !IsConfigured
            ? Path.GetFullPath(storedPath)
            : Path.GetFullPath(Path.Combine(RepoRoot, storedPath.Replace('/', Path.DirectorySeparatorChar)));

    private static StringComparison PathComparison =>
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
}
