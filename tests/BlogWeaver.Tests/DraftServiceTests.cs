using BlogWeaver.Configuration;
using BlogWeaver.Domain;
using BlogWeaver.Services;
using Fisher;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace BlogWeaver.Tests;

public sealed class DraftServiceTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "blogweaver-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
    private DocumentStore _store = null!;
    private BlogRepository _repo = null!;
    private DraftService _drafts = null!;

    private string PostsDir => Path.Combine(_root, "blog", "src", "content", "posts");

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(PostsDir, "2025"));
        File.WriteAllText(Path.Combine(PostsDir, "2025", "hello.md"),
            "---\ntitle: \"Hello\"\ndate: 2025-05-01\ntags: [post, greetings]\n---\n\nFirst body.\n");

        _store = DocumentStore.For(o => FisherSetup.Configure(o, Path.Combine(_root, "test.db")));
        _repo = new BlogRepository(Options.Create(new BlogOptions { RepoRoot = Path.Combine(_root, "blog"), ContentDir = "src/content/posts" }));
        _drafts = new DraftService(_store, _repo, _clock);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _store.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Create_save_and_reload()
    {
        var draft = await _drafts.CreateAsync();
        draft.Title = "A new post";
        draft.Body = "Some words";
        draft.Status = DraftStatus.Ready;
        await _drafts.SaveAsync(draft);

        var loaded = await _drafts.GetAsync(draft.Id);
        Assert.Equal("A new post", loaded!.Title);
        Assert.Equal(DraftStatus.Ready, loaded.Status);
        Assert.Equal(["post"], loaded.Tags);
        Assert.Single(await _drafts.ListAsync());
    }

    [Fact]
    public async Task Automatic_revisions_are_spaced_out()
    {
        var draft = await _drafts.CreateAsync();
        draft.Body = "one";
        Assert.NotNull(await _drafts.SaveAsync(draft));

        _clock.Advance(TimeSpan.FromMinutes(2));
        draft.Body = "one two";
        Assert.Null(await _drafts.SaveAsync(draft));

        _clock.Advance(TimeSpan.FromMinutes(9));
        Assert.NotNull(await _drafts.SaveAsync(draft));

        _clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Null(await _drafts.SaveAsync(draft)); // unchanged content

        Assert.NotNull(await _drafts.SaveAsync(draft, RevisionReason.Manual, "checkpoint"));

        var revisions = await _drafts.RevisionsAsync(draft.Id);
        Assert.Equal(3, revisions.Count);
        Assert.Equal("checkpoint", revisions[0].Label);
    }

    [Fact]
    public async Task Restore_brings_back_old_content_and_keeps_the_current_one()
    {
        var draft = await _drafts.CreateAsync();
        draft.Body = "original";
        var first = await _drafts.SaveAsync(draft);
        _clock.Advance(TimeSpan.FromMinutes(1));
        draft.Body = "rewritten";
        await _drafts.SaveAsync(draft);

        _clock.Advance(TimeSpan.FromMinutes(1));
        await _drafts.RestoreAsync(draft, first!);

        Assert.Equal("original", (await _drafts.GetAsync(draft.Id))!.Body);
        Assert.Contains(await _drafts.RevisionsAsync(draft.Id), r => r.Reason == RevisionReason.BeforeRestore && r.Body == "rewritten");
    }

    [Fact]
    public async Task Delete_is_soft_and_can_be_undone_or_made_permanent()
    {
        var draft = await _drafts.CreateAsync();
        draft.Body = "x";
        await _drafts.SaveAsync(draft);

        await _drafts.DeleteAsync(draft.Id);
        Assert.Empty(await _drafts.ListAsync());
        Assert.Single(await _drafts.ListDeletedAsync());

        await _drafts.UndeleteAsync(draft.Id);
        Assert.Single(await _drafts.ListAsync());

        await _drafts.DeleteAsync(draft.Id);
        await _drafts.PurgeAsync(draft.Id);
        Assert.Empty(await _drafts.ListDeletedAsync());
        Assert.Empty(await _drafts.RevisionsAsync(draft.Id));
    }

    [Fact]
    public async Task Import_edit_export_tracks_sync_state()
    {
        var file = Path.Combine(PostsDir, "2025", "hello.md");
        var original = File.ReadAllText(file);

        var draft = await _drafts.ImportAsync("src/content/posts/2025/hello.md");
        Assert.Equal("Hello", draft.Title);
        Assert.Equal("hello", draft.Slug);
        Assert.Equal(SyncState.InSync, _drafts.SyncStateOf(draft));
        Assert.Equal(original, DraftService.FileText(draft));
        Assert.Equal(["greetings", "post"], await _drafts.TagsAsync());

        draft.Body = "Second body.\n";
        await _drafts.SaveAsync(draft);
        Assert.Equal(SyncState.DraftAhead, _drafts.SyncStateOf(draft));

        File.WriteAllText(file, original.Replace("First", "Fixed"));
        Assert.Equal(SyncState.Diverged, _drafts.SyncStateOf(draft));

        await _drafts.ExportAsync(draft, _repo.SuggestPath(draft));
        Assert.Equal(original.Replace("First body.", "Second body."), File.ReadAllText(file));
        Assert.Equal(SyncState.InSync, _drafts.SyncStateOf((await _drafts.GetAsync(draft.Id))!));

        // Importing the same file again reuses the draft.
        var again = await _drafts.ImportAsync("src/content/posts/2025/hello.md");
        Assert.Equal(draft.Id, again.Id);
        Assert.Single(await _drafts.ListAsync());
    }

    [Fact]
    public async Task Duplicate_copies_content_but_not_the_file_link_or_history()
    {
        var original = await _drafts.ImportAsync("src/content/posts/2025/hello.md");
        original.Body = "Reworked body.\n";
        await _drafts.SaveAsync(original, RevisionReason.Manual, "v2");

        var copy = await _drafts.DuplicateAsync(original);

        Assert.NotEqual(original.Id, copy.Id);
        Assert.Equal("Hello (copy)", copy.Title);
        Assert.Equal("hello-copy", copy.Slug);
        Assert.Equal("Reworked body.\n", copy.Body);
        Assert.Equal(original.Tags, copy.Tags);
        Assert.Equal(DraftStatus.Draft, copy.Status);
        Assert.Null(copy.SourcePath);
        Assert.Null(copy.SourceHash);
        Assert.Equal(SyncState.Unlinked, _drafts.SyncStateOf(copy));
        Assert.Single(await _drafts.RevisionsAsync(copy.Id));
        Assert.EndsWith(Path.Combine("2025", "hello-copy.md"), _repo.SuggestPath(copy));

        // The two are independent from here on.
        copy.Body = "Copy only.\n";
        await _drafts.SaveAsync(copy);
        Assert.Equal("Reworked body.\n", (await _drafts.GetAsync(original.Id))!.Body);
        Assert.Equal(2, (await _drafts.ListAsync()).Count);
    }

    [Fact]
    public async Task New_draft_exports_to_year_and_slug()
    {
        var draft = await _drafts.CreateAsync();
        draft.Title = "Brand New";
        draft.Slug = "brand-new";
        draft.Body = "Hi";
        var path = _repo.SuggestPath(draft);
        Assert.Equal(Path.Combine(PostsDir, "2026", "brand-new.md"), path);

        Assert.Equal(SyncState.Unlinked, _drafts.SyncStateOf(draft));
        await _drafts.ExportAsync(draft, path);
        Assert.Equal("src/content/posts/2026/brand-new.md", draft.SourcePath);
        Assert.Equal(SyncState.InSync, _drafts.SyncStateOf(draft));
        Assert.StartsWith("---\ntitle: \"Brand New\"\ndate: 2026-12-02T", File.ReadAllText(path));
    }

    [Fact]
    public async Task Proofreading_choices_are_saved_and_follow_a_duplicate()
    {
        var draft = await _drafts.CreateAsync();
        draft.AllowedWords.Add("craptions");
        draft.IgnoredLints = "{\"context_hashes\":[15416185960727070453]}";
        await _drafts.SaveAsync(draft);

        var loaded = await _drafts.GetAsync(draft.Id);
        Assert.Equal(["craptions"], loaded!.AllowedWords);
        Assert.Equal(draft.IgnoredLints, loaded.IgnoredLints);

        var copy = await _drafts.DuplicateAsync(loaded);
        copy.AllowedWords.Add("other");
        Assert.Equal(["craptions", "other"], copy.AllowedWords);
        Assert.Equal(["craptions"], loaded.AllowedWords);
        Assert.Equal(draft.IgnoredLints, copy.IgnoredLints);
    }
}
