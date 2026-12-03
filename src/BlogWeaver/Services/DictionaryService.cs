using BlogWeaver.Domain;
using Fisher;
using Fisher.Linq;

namespace BlogWeaver.Services;

/// <summary>
/// The personal dictionary for the editor's proofreader. The proofreader itself runs in the
/// browser; this only stores the words it is told to accept.
/// </summary>
public sealed class DictionaryService(IDocumentStore store, TimeProvider clock)
{
    public const int MaxWordLength = 100;

    public async Task<List<DictionaryWord>> ListAsync(CancellationToken ct = default)
    {
        await using var session = store.QuerySession();
        var words = await session.Query<DictionaryWord>().ToListAsync(ct);
        return words.OrderBy(w => w.Id, StringComparer.OrdinalIgnoreCase).ThenBy(w => w.Id, StringComparer.Ordinal).ToList();
    }

    public async Task<List<string>> WordsAsync(CancellationToken ct = default) =>
        (await ListAsync(ct)).Select(w => w.Id).ToList();

    /// <summary>Adds a word. Returns the stored spelling, or null if it was not a single word or was already there.</summary>
    public async Task<string?> AddAsync(string word, CancellationToken ct = default)
    {
        var normalized = Normalize(word);
        if (normalized is null) return null;

        await using var session = store.LightweightSession();
        if (await session.LoadAsync<DictionaryWord>(normalized, ct) is not null) return null;
        session.Store(new DictionaryWord { Id = normalized, CreatedAt = clock.GetLocalNow() });
        await session.SaveChangesAsync(ct);
        return normalized;
    }

    public async Task RemoveAsync(string word, CancellationToken ct = default)
    {
        await using var session = store.LightweightSession();
        session.Delete<DictionaryWord>(word);
        await session.SaveChangesAsync(ct);
    }

    /// <summary>Trims the word; null when it is empty, too long, or more than one word.</summary>
    public static string? Normalize(string? word)
    {
        var trimmed = word?.Trim() ?? "";
        return trimmed.Length is 0 or > MaxWordLength || trimmed.Any(char.IsWhiteSpace) ? null : trimmed;
    }
}
