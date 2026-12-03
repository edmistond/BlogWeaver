using BlogWeaver.Components;
using BlogWeaver.Configuration;
using BlogWeaver.Services;
using Fisher;

var builder = WebApplication.CreateBuilder(args);

// Machine-specific overrides (repo location, data directory) that should not be committed.
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
builder.Configuration.AddEnvironmentVariables("BLOGWEAVER_");

builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection(StorageOptions.Section));
builder.Services.Configure<BlogOptions>(builder.Configuration.GetSection(BlogOptions.Section));

var storage = builder.Configuration.GetSection(StorageOptions.Section).Get<StorageOptions>() ?? new StorageOptions();
if (string.IsNullOrWhiteSpace(storage.DataDir))
{
    throw new InvalidOperationException(
        "Storage:DataDir is not set. Copy appsettings.Local.example.json to appsettings.Local.json and set it there.");
}
Directory.CreateDirectory(storage.ResolvedDataDir);

builder.Services.AddFisher(options => FisherSetup.Configure(options, storage.DatabasePath))
    .ApplyAllDatabaseChangesOnStartup();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<BlogRepository>();
builder.Services.AddSingleton<DraftService>();
builder.Services.AddSingleton<DictionaryService>();
builder.Services.AddSingleton<MarkdownRenderer>();
builder.Services.AddSingleton<BackupService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BackupService>());

// There is no authentication yet: the app is meant for a private network. Every read and write
// goes through the Blazor circuit (no standalone API endpoints), so adding it later means
// AddAuthentication/AddAuthorization here and RequireAuthorization() on MapRazorComponents below.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    .AddHubOptions(hub =>
    {
        // The editor sends the whole post body on each change; the 32 KB default is too small.
        hub.MaximumReceiveMessageSize = 4 * 1024 * 1024;
    });

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// Seed the tag list from the blog the first time the app runs against it.
var drafts = app.Services.GetRequiredService<DraftService>();
app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
{
    try { await drafts.SeedTagsFromRepoAsync(); }
    catch (Exception ex) { app.Logger.LogWarning(ex, "Could not seed tags from the blog repo"); }
}));

app.Run();

public partial class Program;
