using System.Security.Cryptography;
using System.Text;

namespace IndicoInk.Core;

public sealed record ConferenceSummary(string Url, string Title, string Dates, long? Opened,
    int Annotated, int Available, int Presentations, bool HideLocally);

public sealed record ConferenceActivity(string Url, string Title, string Dates,
    DateTimeOffset? LastOpened, DateTimeOffset? LastAnnotated, bool HasAnnotations);

public sealed record Conference(
    string Url,
    string Title,
    string Dates,
    string Zone,
    List<Talk> Talks,
    bool Web = false
)
{
    // Read at fetch time only. Local refresh history is not a synced agenda edit.
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTimeOffset? FetchedEnd { get; init; }
}

public sealed record Talk(
    string Id,
    string Title,
    string Speaker,
    string Session,
    string Room,
    string Start,
    string End,
    string Url,
    List<Material> Materials,
    string Keywords = "",
    string LinkedAgenda = "",
    bool Archived = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? PreviousId = null
)
{
    public string Day => Start.Length >= 10 ? Start[..10] : "Unscheduled";
    public string Time => Start.Length >= 16 ? Start[11..16] : "";

    public override string ToString() => Title;
}

public sealed record Material(string Title, string Url, string Mime = "", bool Archived = false)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? SizeBytes { get; init; }

    public bool IsGoogle => Links.GoogleExport(Url) != null;
    public bool IsPowerPoint =>
        Mime.Contains("presentation", StringComparison.OrdinalIgnoreCase)
        || Mime.Contains("powerpoint", StringComparison.OrdinalIgnoreCase)
        || Ends(".ppt")
        || Ends(".pptx")
        || Ends(".ppsx");
    public bool IsSlide =>
        IsGoogle
        || IsPowerPoint
        || Ends(".pdf")
        || Mime.Contains("pdf", StringComparison.OrdinalIgnoreCase);

    private bool Ends(string suffix) =>
        (
            Uri.TryCreate(Url, UriKind.Absolute, out var u)
            && u.AbsolutePath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
        ) || Title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);

    public override string ToString() => Title + (Archived ? " (previous version)" : "");
}

public static class Links
{
    public static Uri? BrowserAddress(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url)
        && url.Scheme is "http" or "https" && url.UserInfo.Length == 0 ? url : null;

    public static Uri? Https(string? value, Uri? basis = null) =>
        Uri.TryCreate(basis, value, out var url)
        && url.Scheme == "https"
        && url.UserInfo.Length == 0
            ? url
            : null;

    public static Uri? Web(string? value, Uri? basis = null)
    {
        if (!Uri.TryCreate(basis, value, out var url) || url.UserInfo.Length > 0)
            return null;
        if (url.Scheme != "https" && !(url.Scheme == "http" && url.IsLoopback))
            return null;
        return new UriBuilder(url) { Fragment = "" }.Uri;
    }

    public static Uri? Event(string value)
    {
        var url = Https(value);
        if (url == null)
            return null;
        var parts = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && parts[0] == "event" ? new Uri(url, "/event/" + parts[1]) : null;
    }

    public static Uri? GoogleExport(string value)
    {
        var url = Https(value);
        if (url?.Host != "docs.google.com")
            return null;
        var parts = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var d = Array.IndexOf(parts, "d");
        return parts.FirstOrDefault() == "presentation" && d >= 1 && parts.Length > d + 1
            ? new Uri(url, "/presentation/d/" + parts[d + 1] + "/export/pdf")
            : null;
    }

    // Bump the detector version whenever the criteria for hiding a page change.
    public static string BuildCacheKey(FileInfo pdf) =>
        "builds/v2/" + Hash(pdf.FullName + pdf.Length + "|" + pdf.LastWriteTimeUtc.Ticks);

    public static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}

public record Book(string Event, string Talk, string Deck, string? Version = null)
{
    public const string Notebook = "notebook:";
    public const string UnknownVersion = "unknown";
    public bool IsNotebook => Deck == Notebook;
}

public record SlideReference(string Deck, string Version, int Slide);

public record Sample(float X, float Y, float Pressure = .5f);

public sealed record Mark(
    string Id,
    string Color,
    float Width,
    List<Sample> Points,
    string? Text = null,
    float TextWidth = .32f,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    NotebookAnchor? Anchor = null
)
{
    public static string NewId() => Guid.NewGuid().ToString("N");
}

public record Edit(int Page, Mark? Before, Mark? After)
{
    public static Edit? CommitText(int page, Mark? original, Mark draft, string text)
    {
        // A blank replacement is the same deletion as the trash button.
        // A blank new draft has neither a before nor an after, so has no history.
        var next = string.IsNullOrWhiteSpace(text) ? null : draft with { Text = text.ReplaceLineEndings("\n") };
        return original == next ? null : new(page, original, next);
    }
}

public record ViewState(
    int Page = 1,
    float Zoom = 1,
    double Offset = 0,
    double Left = 0,
    int Pages = 1,
    double? PageOffsetFraction = null,
    bool ShowBuilds = false
);

public record NotePage(int Page, List<Mark> Marks);

public readonly record struct PenSettings(int ColorIndex, float Thickness);

public record Preferences
{
    public string[] Colors { get; init; } =
    ["#111111", "#d13438", "#ca5010", "#107c10", "#0078d4", "#ffffff"];
    public int ColorIndex { get; init; }
    public float Thickness { get; init; } = 2;
    public PenSettings? NotebookPen { get; init; }
    public bool ReferencePenHintShown { get; init; }

    // The old shared values remain the slide pen. Snapshot them on the first
    // change to either pen so an upgrade preserves both initial selections.
    public PenSettings PenFor(Book book) =>
        book.IsNotebook && NotebookPen is { } pen ? pen : new(ColorIndex, Thickness);

    public Preferences WithPen(Book book, PenSettings pen) => book.IsNotebook
        ? this with { NotebookPen = pen }
        : this with
        {
            NotebookPen = NotebookPen ?? new PenSettings(ColorIndex, Thickness),
            ColorIndex = pen.ColorIndex,
            Thickness = pen.Thickness,
        };

    public bool AnnotatedOnly { get; init; }
    public bool LocalAgendaTime { get; init; }
    public bool NotebookListAnnotatedOnly { get; init; }
    public string Endpoint { get; init; } = "https://api.openai.com/v1";
    public string Model { get; init; } = "gpt-5.6-sol";
    public string Effort { get; init; } = "medium";
    public string[] TrustedAgendaServices { get; init; } = [];
    public bool Logging { get; init; }
}
