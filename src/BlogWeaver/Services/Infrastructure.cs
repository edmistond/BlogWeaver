using BlogWeaver.Configuration;
using BlogWeaver.Domain;
using Fisher;
using Markdig;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Weasel.Core;

namespace BlogWeaver.Services;

/// <summary>The one place the document store is configured, shared by the app and its tests.</summary>
public static class FisherSetup
{
    public static void Configure(StoreOptions options, string databasePath)
    {
        options.Connection($"Data Source={databasePath}");
        options.ConfigureSerialization(enumStorage: EnumStorage.AsString);
        options.Schema.For<Draft>().SoftDeleted();
        options.Schema.For<DraftRevision>().Index(x => x.DraftId);
    }
}

/// <summary>Markdown to HTML for the preview pane. An approximation of what Astro will produce.</summary>
public sealed class MarkdownRenderer
{
    private readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();

    public string ToHtml(string markdown) => Markdown.ToHtml(markdown ?? "", _pipeline);
}

/// <summary>
/// Seam for sending a draft to an agent for editorial feedback. Nothing implements it yet;
/// register an implementation and a UI entry point when that feature is designed.
/// </summary>
public interface IEditorialReviewer
{
    Task<EditorialFeedback> ReviewAsync(Draft draft, CancellationToken ct = default);
}

/// <summary>
/// Copies the database into the backups folder once a day. Drafts that have not been exported
/// exist nowhere else, so this is the only safety net for them.
/// </summary>
public sealed class BackupService(IOptions<StorageOptions> options, TimeProvider clock, ILogger<BackupService> logger) : BackgroundService
{
    private readonly StorageOptions _options = options.Value;

    public string BackupDir => _options.BackupDir;

    public IReadOnlyList<FileInfo> List() =>
        Directory.Exists(BackupDir)
            ? new DirectoryInfo(BackupDir).GetFiles("blogweaver-*.db").OrderByDescending(f => f.Name).ToList()
            : [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        do
        {
            try
            {
                var today = clock.GetLocalNow().ToString("yyyyMMdd");
                if (!List().Any(f => f.Name.StartsWith($"blogweaver-{today}"))) await BackupNowAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Database backup failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Writes a consistent copy of the live database and prunes old copies.</summary>
    public async Task<string> BackupNowAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_options.DatabasePath)) return "";
        Directory.CreateDirectory(BackupDir);
        var target = Path.Combine(BackupDir, $"blogweaver-{clock.GetLocalNow():yyyyMMdd-HHmmss}.db");

        await using (var connection = new SqliteConnection($"Data Source={_options.DatabasePath};Pooling=False"))
        {
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "VACUUM INTO $target";
            command.Parameters.AddWithValue("$target", target);
            await command.ExecuteNonQueryAsync(ct);
        }

        foreach (var old in List().Skip(Math.Max(1, _options.BackupsToKeep))) old.Delete();
        logger.LogInformation("Database backed up to {Target}", target);
        return target;
    }
}
