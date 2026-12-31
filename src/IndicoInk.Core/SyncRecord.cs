using System.Text.Json;
using System.Text.Json.Serialization;

namespace IndicoInk.Core;

public sealed record SyncConnection(string Folder, Guid Workspace, bool Paused = false);

internal sealed record SyncKey(
    string Kind, string Event, string Talk = "", string Deck = "", string Version = "",
    int Slide = 0, Guid Page = default, int Position = 0, string Mark = "");

internal sealed record SyncBatch(Guid Id, SyncRecord[] Records);

internal sealed record SyncRecord(
    Guid Workspace, Guid Id, SyncKey Key, Guid[] Parents, string? Value, string? Branch = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? LastAnnotated = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Generation = 0)
{
    internal const int MaxNoteLength = 65536;
    internal const int MaxBytes = 8 * 1024 * 1024;

    internal static bool IsVersion(string? version) =>
        version is { Length: 64 } && version.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal void Validate(Guid workspace, Guid file)
    {
        if (Id != file || Id == Guid.Empty || Workspace != workspace || Key == null || Generation < 0
            || Parents == null || Parents.Length > 1024 || Parents.Distinct().Count() != Parents.Length
            || Parents.Contains(Id) || Parents.Contains(Guid.Empty) || !Address(Key.Event))
            throw new InvalidDataException("Invalid sync record identity.");
        if (LastAnnotated is long time && (Key.Kind != "mark" || time < 0
            || time > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()))
            throw new InvalidDataException("Invalid annotation timestamp.");
        if (Key.Kind == "delete")
        {
            if (Key != new SyncKey("delete", Key.Event) || Generation == 0
                || Value != null || Branch != null || Parents.Length != 0)
                throw new InvalidDataException("Invalid conference deletion.");
            return;
        }
        if (Key.Kind is "conference" or "bookmark")
        {
            if (Key != (Key.Kind == "conference" ? new("conference", Key.Event)
                : new SyncKey("bookmark", Key.Event, Key.Talk))
                || Value == null || Branch != null)
                throw new InvalidDataException("Invalid conference or bookmark record.");
            if (Key.Kind == "conference")
            {
                var ev = Read<Conference>(Value);
                if (ev.Url != Key.Event || ev.Title == null || ev.Dates == null || ev.Zone == null
                    || ev.Talks == null || ev.Talks.Count > 20000
                    || ev.Talks.Any(t => t == null || !Name(t.Id) || t.Title == null
                        || t.Start == null || t.End == null || t.Speaker == null || t.Room == null
                        || t.Session == null || t.Keywords == null || t.LinkedAgenda == null
                        || !OptionalAddress(t.Url) || !OptionalAddress(t.LinkedAgenda)
                        || t.Materials == null || t.Materials.Any(m => m == null || !Address(m.Url)
                            || m.Title == null || m.Mime == null))
                    || ev.Talks.Select(t => t.Id).Distinct().Count() != ev.Talks.Count)
                    throw new InvalidDataException("Invalid synced agenda.");
            }
            else if (!Name(Key.Talk) || Value is not ("true" or "false"))
                throw new InvalidDataException("Invalid bookmark.");
            return;
        }
        if (!Name(Key.Talk)
            || (Key.Deck == Book.Notebook
                ? Key.Page == Guid.Empty || Key.Position is < 1 or > 10000 || Key.Slide != 0 || Key.Version != ""
                : !Address(Key.Deck) || (!IsVersion(Key.Version) && Key.Version != Book.UnknownVersion)
                    || Key.Page != Guid.Empty || Key.Position != 0 || Key.Slide is < 1 or > 10000))
            throw new InvalidDataException("Invalid synced page identity.");
        if (Key.Kind == "reference" && Key.Deck == Book.Notebook && Key.Mark == ""
            && Branch == null && Value != null)
        {
            var reference = Read<SlideReference>(Value);
            if (!Address(reference.Deck) || !IsVersion(reference.Version)
                || reference.Slide is < 1 or > 10000)
                throw new InvalidDataException("Invalid notebook slide reference.");
            return;
        }
        if (Key.Kind != "mark" || !Name(Key.Mark) || !Name(Branch))
            throw new InvalidDataException("Invalid annotation identity.");
        if (Value == null)
            return;
        var mark = Read<Mark>(Value);
        if (mark.Anchor is { } anchor && (Key.Deck != Book.Notebook
            || anchor.LegacySlide is < 1 or > 10000
            || (anchor.Source is { } link && (anchor.LegacySlide != null || !Address(link.Deck)
                || !IsVersion(link.Version) || link.Slide is < 1 or > 10000))))
            throw new InvalidDataException("Invalid notebook writing reference.");
        if (mark.Id != Key.Mark || mark.Color is not { Length: 7 } || mark.Color[0] != '#'
            || !mark.Color[1..].All(Uri.IsHexDigit) || !float.IsFinite(mark.Width) || mark.Width <= 0
            || !float.IsFinite(mark.TextWidth) || mark.Points == null || mark.Points.Count is < 1 or > 100000
            || mark.Text?.Length > MaxNoteLength || mark.Points.Any(p => p == null || !float.IsFinite(p.X)
                || !float.IsFinite(p.Y) || !float.IsFinite(p.Pressure)))
            throw new InvalidDataException("Invalid synced annotation.");
    }

    private static bool Address(string? value) => value is { Length: <= 8192 } && Links.Web(value) != null;
    private static bool OptionalAddress(string? value) => value == "" || Address(value);
    private static bool Name(string? value) => value is { Length: > 0 and <= 256 };
    private static T Read<T>(string value) =>
        JsonSerializer.Deserialize<T>(value) ?? throw new InvalidDataException("Missing sync value.");
}
