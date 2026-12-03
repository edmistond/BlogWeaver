namespace BlogWeaver.Domain;

public enum DraftStatus
{
    Draft,
    Ready,
}

/// <summary>A post being worked on. Stored as a Fisher document.</summary>
public class Draft
{
    public Guid Id { get; set; }

    public string Title { get; set; } = "";
    public string Slug { get; set; } = "";

    /// <summary>The frontmatter date exactly as written, so existing posts export unchanged.</summary>
    public string? Date { get; set; }

    public string? Summary { get; set; }
    public List<string> Tags { get; set; } = [];
    public string? Permalink { get; set; }
    public string Body { get; set; } = "";

    public DraftStatus Status { get; set; } = DraftStatus.Draft;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    // --- Link to the file this draft was imported from or last exported to ---

    /// <summary>Repo-relative path with forward slashes, or an absolute path when outside the repo.</summary>
    public string? SourcePath { get; set; }

    /// <summary>Hash of the file as it was when last imported or exported.</summary>
    public string? SourceHash { get; set; }

    /// <summary>Original frontmatter text, kept so unchanged lines and unknown keys survive export.</summary>
    public string RawFrontmatter { get; set; } = "";

    /// <summary>Blank lines between the frontmatter and the body in the source file.</summary>
    public string BodySeparator { get; set; } = "\n";

    /// <summary>Line ending of the source file.</summary>
    public string NewLine { get; set; } = "\n";

    public DateTimeOffset? LastExportedAt { get; set; }

    // --- Proofreading choices for this post only. Not part of the exported file. ---

    /// <summary>Words the proofreader accepts in this post, on top of the app-wide dictionary.</summary>
    public List<string> AllowedWords { get; set; } = [];

    /// <summary>
    /// Individual issues dismissed in this post, as exported by Harper. Opaque: it holds 64-bit
    /// hashes that JavaScript cannot parse as numbers, so it is passed around as text, unread.
    /// </summary>
    public string? IgnoredLints { get; set; }
}

public enum RevisionReason
{
    Auto,
    Manual,
    BeforeExport,
    BeforeImport,
    BeforeRestore,
    Imported,
    BeforeTool,
}

/// <summary>A point-in-time copy of a draft's content.</summary>
public class DraftRevision
{
    public Guid Id { get; set; }
    public Guid DraftId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public RevisionReason Reason { get; set; }
    public string? Label { get; set; }

    public string Title { get; set; } = "";
    public string Slug { get; set; } = "";
    public string? Date { get; set; }
    public string? Summary { get; set; }
    public List<string> Tags { get; set; } = [];
    public string? Permalink { get; set; }
    public string Body { get; set; } = "";

    public string ContentHash { get; set; } = "";
    public int WordCount { get; set; }
}

/// <summary>A known tag. The id is the tag text itself.</summary>
public class Tag
{
    public string Id { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Feedback from an editorial reviewer. Nothing produces these yet; the type exists so the
/// storage shape is settled before an agent is wired in.
/// </summary>
public class EditorialFeedback
{
    public Guid Id { get; set; }
    public Guid DraftId { get; set; }
    public string DraftContentHash { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public string Reviewer { get; set; } = "";
    public string Summary { get; set; } = "";
    public List<EditorialNote> Notes { get; set; } = [];
}

public class EditorialNote
{
    public string? Quote { get; set; }
    public string Comment { get; set; } = "";
    public string? Category { get; set; }
}

/// <summary>A word the proofreader should accept. The id is the word exactly as spelled.</summary>
public class DictionaryWord
{
    public string Id { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
