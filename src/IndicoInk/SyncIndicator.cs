using IndicoInk.Core;

namespace IndicoInk;

// A null count means sync isn't paused. A paused, empty queue still needs a badge.
internal readonly record struct SyncIndicator(bool Warning, int? PausedCount)
{
    internal static SyncIndicator Read(Library db, SyncConnection? connection, string? error) =>
        new(error != null, connection?.Paused == true ? db.PendingSync : null);

    internal string Caption => PausedCount switch
    {
        null => "",
        0 => "Sync paused. No local changes queued.",
        1 => "Sync paused. 1 local change will be shared when sync resumes.",
        var n => $"Sync paused. {n} local changes will be shared when sync resumes.",
    };

    internal string SettingsName => Warning ? "Settings · Folder sync needs attention"
        : PausedCount == null ? "Settings" : "Settings · " + Caption;
}
