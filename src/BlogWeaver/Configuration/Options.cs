namespace BlogWeaver.Configuration;

/// <summary>Where BlogWeaver keeps its own data. Bound from the "Storage" section.</summary>
public sealed class StorageOptions
{
    public const string Section = "Storage";

    /// <summary>Directory holding the database and its backups. Required; "~" expands to the user's home.</summary>
    public string DataDir { get; set; } = "";

    public string DatabaseFile { get; set; } = "blogweaver.db";

    public int BackupsToKeep { get; set; } = 14;

    public string ResolvedDataDir => PathHelper.Expand(DataDir);
    public string DatabasePath => Path.Combine(ResolvedDataDir, DatabaseFile);
    public string BackupDir => Path.Combine(ResolvedDataDir, "backups");
}

/// <summary>The Astro blog checkout that posts are imported from and exported to. Bound from "Blog".</summary>
public sealed class BlogOptions
{
    public const string Section = "Blog";

    /// <summary>Root of the blog's git checkout. Optional; import and export are unavailable without it.</summary>
    public string RepoRoot { get; set; } = "";

    /// <summary>Posts directory relative to <see cref="RepoRoot"/>.</summary>
    public string ContentDir { get; set; } = "";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(RepoRoot) && !string.IsNullOrWhiteSpace(ContentDir);
    public string ResolvedRepoRoot => PathHelper.Expand(RepoRoot);
    public string ContentRoot => Path.GetFullPath(Path.Combine(ResolvedRepoRoot, ContentDir));
}

public static class PathHelper
{
    /// <summary>Expands a leading "~" to the current user's home directory and returns a full path.</summary>
    public static string Expand(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        path = path.Trim();
        if (path == "~" || path.StartsWith("~/") || path.StartsWith("~\\"))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            path = Path.Combine(home, path[1..].TrimStart('/', '\\'));
        }
        return Path.GetFullPath(path);
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="root"/> or lies beneath it.</summary>
    public static bool IsUnder(string path, string root)
    {
        if (string.IsNullOrEmpty(root)) return false;
        var rel = Path.GetRelativePath(root, path);
        return rel != ".." && !rel.StartsWith(".." + Path.DirectorySeparatorChar) && !Path.IsPathRooted(rel);
    }
}
