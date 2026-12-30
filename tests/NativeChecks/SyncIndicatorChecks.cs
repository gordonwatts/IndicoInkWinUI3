using IndicoInk;
using IndicoInk.Core;

internal static class SyncIndicatorChecks
{
    internal static void Run(string temp)
    {
        var folder = Path.Combine(temp, "sync-indicator");
        var paused = new SyncConnection(Path.Combine(temp, "shared"), Guid.NewGuid(), true);
        const string url = "https://indico.example/event/53/";
        var talk = new Talk("a", "One", "", "", "", "2026-05-01 09:00", "", "", []);
        static void Check(Library db, int count, string expected)
        {
            var state = SyncIndicator.Read(db, db.SyncConnection, null);
            if (state.Warning || state.PausedCount != count || !state.Caption.StartsWith("Sync paused.")
                || !state.Caption.Contains(expected) || !state.SettingsName.Contains(state.Caption))
                throw new Exception($"Wrong paused count or accessible label: {state}");
        }

        using (var db = new Library(folder))
        {
            db.ConnectSync(paused);
            Check(db, 0, "No local changes");
            db.Save(new(url, "Test", "", "", [talk]));
            Check(db, 1, "1 local change will");
            db.Bookmark(url, talk.Id, true);
            Check(db, 2, "2 local changes");
        }
        using (var db = new Library(folder))
        {
            Check(db, 2, "2 local changes");
            db.Setting("folderSync", paused with { Paused = false });
            var error = SyncIndicator.Read(db, db.SyncConnection, "Folder unavailable");
            var recovered = SyncIndicator.Read(db, db.SyncConnection, null);
            if (!error.Warning || !error.SettingsName.Contains("needs attention") || recovered != default
                || recovered.SettingsName != "Settings" || recovered.Caption != "" || db.PendingSync != 2)
                throw new Exception("Resume, error and recovery must leave the queue intact and clear stale badges.");
        }
        Console.WriteLine("PASS paused sync queue, restart, resume, error and recovery.");
    }
}
