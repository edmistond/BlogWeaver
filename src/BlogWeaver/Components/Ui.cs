using BlogWeaver.Domain;
using BlogWeaver.Services;

namespace BlogWeaver.Components;

/// <summary>Small display helpers shared by the pages.</summary>
public static class Ui
{
    public static string Ago(DateTimeOffset when)
    {
        var span = DateTimeOffset.Now - when;
        if (span < TimeSpan.FromMinutes(1)) return "just now";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes} min ago";
        if (span < TimeSpan.FromDays(1)) return $"{(int)span.TotalHours} hr ago";
        if (span < TimeSpan.FromDays(7)) return $"{(int)span.TotalDays} d ago";
        return when.ToLocalTime().ToString("d MMM yyyy");
    }

    public static string Stamp(DateTimeOffset when) => when.ToLocalTime().ToString("d MMM yyyy, HH:mm");

    public static string Label(SyncState state) => state switch
    {
        SyncState.Unlinked => "Not exported",
        SyncState.InSync => "In sync",
        SyncState.DraftAhead => "Unexported changes",
        SyncState.FileChanged => "File changed",
        SyncState.Diverged => "Draft and file differ",
        SyncState.FileMissing => "File missing",
        _ => state.ToString(),
    };

    public static string Tone(SyncState state) => state switch
    {
        SyncState.InSync => "good",
        SyncState.DraftAhead => "accent",
        SyncState.FileChanged or SyncState.Diverged or SyncState.FileMissing => "warn",
        _ => "muted",
    };

    public static string Label(RevisionReason reason) => reason switch
    {
        RevisionReason.Auto => "Autosave",
        RevisionReason.Manual => "Snapshot",
        RevisionReason.BeforeExport => "Before export",
        RevisionReason.BeforeImport => "Before re-import",
        RevisionReason.BeforeRestore => "Before restore",
        RevisionReason.Imported => "Imported",
        RevisionReason.BeforeTool => "Before a tool ran",
        _ => reason.ToString(),
    };

    public static string TitleOf(Draft draft) => string.IsNullOrWhiteSpace(draft.Title) ? "Untitled" : draft.Title;
}
