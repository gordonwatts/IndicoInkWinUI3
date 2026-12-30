using IndicoInk.Core;

namespace IndicoInk;

internal static class ConferenceRemoval
{
    internal static async Task<bool> Request(Library db, ConferenceSummary item, bool everywhere,
        Func<string, string, string, Task<bool>> confirm, CancellationToken ct)
    {
        var hide = item.HideLocally && !everywhere;
        var title = everywhere ? $"Delete “{item.Title}” on all devices?"
            : hide ? $"Hide “{item.Title}” on this device?" : $"Delete “{item.Title}” on this device?";
        var explanation = everywhere
            ? "This deletes the conference, notes, annotations, bookmarks and downloaded slides from "
                + "this device and all devices syncing this library. Offline or paused devices delete their "
                + "copies when they next sync. You can’t undo this in IndicoInk. "
                + "Exports and external backups are not deleted."
            : hide ? "The conference continues syncing. You can show it again by opening its URL. "
                + "Connected assistants can still access it."
            : "This removes its local notes, bookmarks and cached slides from this device.";
        if (!await confirm(title, explanation, everywhere ? "Delete on all devices" : hide ? "Hide" : "Delete"))
            return false;
        ct.ThrowIfCancellationRequested();
        if (everywhere)
            db.DeleteEverywhere(item.Url);
        else
            db.Delete(item.Url);
        return true;
    }
}
