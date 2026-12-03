using BlogWeaver.Services;
using Fisher;
using Microsoft.Extensions.Time.Testing;

namespace BlogWeaver.Tests;

public sealed class DictionaryServiceTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "blogweaver-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
    private DocumentStore _store = null!;
    private DictionaryService _dictionary = null!;

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _store = DocumentStore.For(o => FisherSetup.Configure(o, Path.Combine(_root, "test.db")));
        _dictionary = new DictionaryService(_store, _clock);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _store.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Add_list_and_remove()
    {
        Assert.Equal("BlogWeaver", await _dictionary.AddAsync("  BlogWeaver "));
        Assert.Equal("astro", await _dictionary.AddAsync("astro"));

        Assert.Equal(["astro", "BlogWeaver"], await _dictionary.WordsAsync());

        await _dictionary.RemoveAsync("astro");
        Assert.Equal(["BlogWeaver"], await _dictionary.WordsAsync());
    }

    [Fact]
    public async Task Adding_a_known_word_again_changes_nothing()
    {
        await _dictionary.AddAsync("Astro");
        Assert.Null(await _dictionary.AddAsync("Astro"));
        Assert.Single(await _dictionary.WordsAsync());
    }

    [Fact]
    public async Task Spellings_that_differ_only_by_case_are_separate_words()
    {
        await _dictionary.AddAsync("Astro");
        Assert.Equal("astro", await _dictionary.AddAsync("astro"));
        Assert.Equal(2, (await _dictionary.WordsAsync()).Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("two words")]
    public async Task Rejects_anything_that_is_not_one_word(string input)
    {
        Assert.Null(await _dictionary.AddAsync(input));
        Assert.Empty(await _dictionary.WordsAsync());
    }
}
