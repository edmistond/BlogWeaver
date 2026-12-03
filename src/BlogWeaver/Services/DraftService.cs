using BlogWeaver.Domain;
using BlogWeaver.Posts;
using Fisher;
using Fisher.Linq;
using Fisher.Linq.SoftDeletes;

namespace BlogWeaver.Services;

/// <summary>How a draft relates to the file it is linked to.</summary>
public enum SyncState
{
    /// <summary>Never imported or exported.</summary>
    Unlinked,
    /// <summary>The draft and the file have the same content.</summary>
    InSync,
    /// <summary>The draft has changes the file does not.</summary>
    DraftAhead,
    /// <summary>The file was edited outside the app; the draft is untouched.</summary>
    FileChanged,
    /// <summary>Both the draft and the file changed since they last matched.</summary>
    Diverged,
    /// <summary>The linked file no longer exists.</summary>
    FileMissing,
}

/// <summary>
/// All draft, revision and tag persistence. Each call opens its own short-lived Fisher session,
/// because a Blazor Server scope lives as long as the browser tab does.
/// </summary>
public sealed class DraftService(IDocumentStore store, BlogRepository repo, TimeProvider clock)
{
    public static readonly TimeSpan AutoSnapshotInterval = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ThinAfter = TimeSpan.FromDays(30);

    // ---------- Drafts ----------

    public async Task<List<Draft>> ListAsync(CancellationToken ct = default)
    {
        await using var session = store.QuerySession();
        var drafts = await session.Query<Draft>().ToListAsync(ct);
        return drafts.OrderByDescending(d => d.UpdatedAt).ToList();
    }

    public async Task<List<Draft>> ListDeletedAsync(CancellationToken ct = default)
    {
        await using var session = store.QuerySession();
        var drafts = await session.Query<Draft>().IsDeleted().ToListAsync(ct);
        return drafts.OrderByDescending(d => d.UpdatedAt).ToList();
    }

    public async Task<Draft?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var session = store.QuerySession();
        return await session.LoadAsync<Draft>(id, ct);
    }

    public async Task<Draft> CreateAsync(CancellationToken ct = default)
    {
        var now = clock.GetLocalNow();
        var draft = new Draft
        {
            Id = Guid.CreateVersion7(),
            Date = now.ToString("yyyy-MM-dd'T'HH:mm:sszzz"),
            Tags = ["post"],
            CreatedAt = now,
            UpdatedAt = now,
        };
        await using var session = store.LightweightSession();
        session.Store(draft);
        await session.SaveChangesAsync(ct);
        return draft;
    }

    /// <summary>
    /// Makes an independent copy of a draft to rework separately. The copy keeps the content and
    /// frontmatter but not the link to a file, so it can never overwrite the original's post by
    /// accident, and it starts with its own empty history.
    /// </summary>
    public async Task<Draft> DuplicateAsync(Draft source, CancellationToken ct = default)
    {
        var now = clock.GetLocalNow();
        var title = string.IsNullOrWhiteSpace(source.Title) ? "Untitled (copy)" : $"{source.Title} (copy)";
        var copy = new Draft
        {
            Id = Guid.CreateVersion7(),
            Title = title,
            Slug = Slug.From(title),
            Date = source.Date,
            Summary = source.Summary,
            Tags = [.. source.Tags],
            Permalink = source.Permalink,
            Body = source.Body,
            Status = DraftStatus.Draft,
            CreatedAt = now,
            RawFrontmatter = source.RawFrontmatter,
            BodySeparator = source.BodySeparator,
            NewLine = source.NewLine,
            AllowedWords = [.. source.AllowedWords],
            IgnoredLints = source.IgnoredLints,
        };
        await SaveAsync(copy, ct: ct);
        return copy;
    }

    /// <summary>
    /// Saves a draft and, when the snapshot policy calls for it, a revision alongside.
    /// Returns the revision that was created, if any.
    /// </summary>
    public async Task<DraftRevision?> SaveAsync(Draft draft, RevisionReason reason = RevisionReason.Auto, string? label = null, CancellationToken ct = default)
    {
        draft.UpdatedAt = clock.GetLocalNow();
        await using var session = store.LightweightSession();
        session.Store(draft);

        var revisions = await session.Query<DraftRevision>().Where(r => r.DraftId == draft.Id).ToListAsync(ct);
        var revision = NextRevision(draft, revisions, reason, label);
        if (revision is not null)
        {
            session.Store(revision);
            foreach (var stale in Thinned(revisions, revision.CreatedAt)) session.Delete(stale);
        }

        await session.SaveChangesAsync(ct);
        return revision;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var session = store.LightweightSession();
        session.Delete<Draft>(id);
        await session.SaveChangesAsync(ct);
    }

    public async Task UndeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var session = store.LightweightSession();
        session.UndoDeleteWhere<Draft>(d => d.Id == id);
        await session.SaveChangesAsync(ct);
    }

    /// <summary>Removes a draft and its history for good.</summary>
    public async Task PurgeAsync(Guid id, CancellationToken ct = default)
    {
        await using var session = store.LightweightSession();
        session.HardDelete<Draft>(id);
        session.DeleteWhere<DraftRevision>(r => r.DraftId == id);
        await session.SaveChangesAsync(ct);
    }

    // ---------- Revisions ----------

    public async Task<List<DraftRevision>> RevisionsAsync(Guid draftId, CancellationToken ct = default)
    {
        await using var session = store.QuerySession();
        var revisions = await session.Query<DraftRevision>().Where(r => r.DraftId == draftId).ToListAsync(ct);
        return revisions.OrderByDescending(r => r.CreatedAt).ToList();
    }

    /// <summary>Puts a revision's content back into the draft, snapshotting the current state first.</summary>
    public async Task RestoreAsync(Draft draft, DraftRevision revision, CancellationToken ct = default)
    {
        await SaveAsync(draft, RevisionReason.BeforeRestore, ct: ct);
        draft.Title = revision.Title;
        draft.Slug = revision.Slug;
        draft.Date = revision.Date;
        draft.Summary = revision.Summary;
        draft.Tags = [.. revision.Tags];
        draft.Permalink = revision.Permalink;
        draft.Body = revision.Body;
        await SaveAsync(draft, ct: ct);
    }

    /// <summary>Decides whether this save should also record a revision.</summary>
    public DraftRevision? NextRevision(Draft draft, IReadOnlyCollection<DraftRevision> existing, RevisionReason reason, string? label)
    {
        var hash = ContentHash(draft);
        var latest = existing.MaxBy(r => r.CreatedAt);
        var now = clock.GetLocalNow();

        if (reason == RevisionReason.Auto)
        {
            if (string.IsNullOrWhiteSpace(draft.Body) && string.IsNullOrWhiteSpace(draft.Title)) return null;
            if (latest is not null && (latest.ContentHash == hash || now - latest.CreatedAt < AutoSnapshotInterval)) return null;
        }
        else if (reason != RevisionReason.Manual && latest?.ContentHash == hash)
        {
            return null;
        }

        return new DraftRevision
        {
            Id = Guid.CreateVersion7(),
            DraftId = draft.Id,
            CreatedAt = now,
            Reason = reason,
            Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim(),
            Title = draft.Title,
            Slug = draft.Slug,
            Date = draft.Date,
            Summary = draft.Summary,
            Tags = [.. draft.Tags],
            Permalink = draft.Permalink,
            Body = draft.Body,
            ContentHash = hash,
            WordCount = PostFile.CountWords(draft.Body),
        };
    }

    /// <summary>Old automatic revisions to drop: beyond <see cref="ThinAfter"/>, only the last of each day is kept.</summary>
    public static IEnumerable<DraftRevision> Thinned(IEnumerable<DraftRevision> revisions, DateTimeOffset now) =>
        revisions
            .Where(r => r.Reason == RevisionReason.Auto && now - r.CreatedAt > ThinAfter)
            .GroupBy(r => r.CreatedAt.Date)
            .SelectMany(day => day.OrderByDescending(r => r.CreatedAt).Skip(1));

    // ---------- Files ----------

    public static PostFields FieldsOf(Draft d) => new(d.Title, d.Date, d.Summary, d.Tags, d.Permalink);

    /// <summary>The exact text this draft would be written as.</summary>
    public static string FileText(Draft d)
    {
        // A file that came from the repo is written back exactly as edited, even if it has no final
        // newline. A draft that has never been a file gets one, as editors and linters expect.
        var body = d.SourcePath is null && !d.Body.EndsWith('\n') ? d.Body + "\n" : d.Body;
        return PostFile.Render(FieldsOf(d), d.RawFrontmatter, d.BodySeparator, body, d.NewLine);
    }

    public static string ContentHash(Draft d) => PostFile.Hash(FileText(d));

    public SyncState SyncStateOf(Draft draft)
    {
        if (string.IsNullOrEmpty(draft.SourcePath)) return SyncState.Unlinked;
        var fileHash = repo.HashSource(draft.SourcePath);
        if (fileHash is null) return SyncState.FileMissing;

        var draftHash = ContentHash(draft);
        if (fileHash == draftHash) return SyncState.InSync;
        if (fileHash == draft.SourceHash) return SyncState.DraftAhead;
        return draftHash == draft.SourceHash ? SyncState.FileChanged : SyncState.Diverged;
    }

    public async Task<Draft?> FindBySourceAsync(string storedPath, CancellationToken ct = default) =>
        (await ListAsync(ct)).FirstOrDefault(d => d.SourcePath == storedPath);

    /// <summary>
    /// Imports a repo post. A post that is already linked to a draft is re-read into that draft,
    /// after its current state is saved as a revision.
    /// </summary>
    public async Task<Draft> ImportAsync(string storedPath, CancellationToken ct = default)
    {
        var text = repo.ReadSource(storedPath) ?? throw new FileNotFoundException("Post not found in the blog repo.", storedPath);
        var parsed = PostFile.Parse(text);
        var now = clock.GetLocalNow();

        var draft = await FindBySourceAsync(storedPath, ct);
        if (draft is not null) await SaveAsync(draft, RevisionReason.BeforeImport, ct: ct);
        draft ??= new Draft { Id = Guid.CreateVersion7(), CreatedAt = now, Status = DraftStatus.Ready };

        draft.Title = parsed.Fields.Title;
        draft.Slug = Path.GetFileNameWithoutExtension(storedPath);
        draft.Date = parsed.Fields.Date;
        draft.Summary = parsed.Fields.Summary;
        draft.Tags = [.. parsed.Fields.Tags];
        draft.Permalink = parsed.Fields.Permalink;
        draft.Body = parsed.Body;
        draft.RawFrontmatter = parsed.RawFrontmatter;
        draft.BodySeparator = parsed.BodySeparator;
        draft.NewLine = parsed.NewLine;
        draft.SourcePath = storedPath;
        draft.SourceHash = PostFile.Hash(text);

        await SaveAsync(draft, RevisionReason.Imported, ct: ct);
        await EnsureTagsAsync(draft.Tags, ct);
        return draft;
    }

    /// <summary>Writes the draft to disk and links it to that file.</summary>
    public async Task ExportAsync(Draft draft, string fullPath, CancellationToken ct = default)
    {
        await SaveAsync(draft, RevisionReason.BeforeExport, ct: ct);

        var text = FileText(draft);
        draft.SourceHash = repo.Write(fullPath, text);
        draft.SourcePath = repo.ToStoredPath(fullPath);

        // Re-read our own output so the stored frontmatter matches what is now on disk.
        var parsed = PostFile.Parse(text);
        draft.RawFrontmatter = parsed.RawFrontmatter;
        draft.BodySeparator = parsed.BodySeparator;
        draft.Body = parsed.Body;
        draft.LastExportedAt = clock.GetLocalNow();

        await SaveAsync(draft, ct: ct);
    }

    // ---------- Tags ----------

    public async Task<List<string>> TagsAsync(CancellationToken ct = default)
    {
        await using var session = store.QuerySession();
        var tags = await session.Query<Tag>().ToListAsync(ct);
        return tags.Select(t => t.Id).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Adds any tags that are not yet known. Returns how many were new.</summary>
    public async Task<int> EnsureTagsAsync(IEnumerable<string> names, CancellationToken ct = default)
    {
        var wanted = names.Select(NormalizeTag).Where(n => n.Length > 0).Distinct().ToList();
        if (wanted.Count == 0) return 0;

        await using var session = store.LightweightSession();
        var known = (await session.Query<Tag>().ToListAsync(ct)).Select(t => t.Id).ToHashSet();
        var added = wanted.Where(n => !known.Contains(n)).ToList();
        foreach (var name in added) session.Store(new Tag { Id = name, CreatedAt = clock.GetLocalNow() });
        if (added.Count > 0) await session.SaveChangesAsync(ct);
        return added.Count;
    }

    public async Task DeleteTagAsync(string name, CancellationToken ct = default)
    {
        await using var session = store.LightweightSession();
        session.Delete<Tag>(name);
        await session.SaveChangesAsync(ct);
    }

    public Task<int> SeedTagsFromRepoAsync(CancellationToken ct = default) =>
        EnsureTagsAsync(repo.ListPosts().SelectMany(p => p.Tags), ct);

    public static string NormalizeTag(string tag) => tag.Trim().Trim(',').Trim();
}
