using System.Globalization;
using System.Text.RegularExpressions;

namespace IndicoInk.Core;

public static class ExportName
{
    public static string Markdown(string conference, string dates, string? talk = null)
    {
        static string Clean(string text) => Regex.Replace(text, @"[\s\x00-\x1f<>:""/\\|?*]+", " ").Trim();
        var title = Clean(conference);
        if (title.Length == 0) title = "indico-notes";
        var contribution = Clean(talk ?? "");
        if (contribution.Length > 0) title += " - " + contribution;
        var iso = Regex.Match(dates, @"^\s*(\d{4}-\d{2}-\d{2})\b");
        var english = Regex.Match(dates, @"^\s*([a-zA-Z]+)\s+(\d{1,2})(?:\s*[-–]\s*(?:[a-zA-Z]+\s+)?\d{1,2})?,?\s*(\d{4})\b");
        var firstDay = iso.Success ? iso.Groups[1].Value
            : $"{english.Groups[1].Value} {english.Groups[2].Value} {english.Groups[3].Value}";
        if (DateOnly.TryParseExact(firstDay, ["yyyy-MM-dd", "MMMM d yyyy"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var start))
            title = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " - " + title;
        const string suffix = " notes.md";
        if (title.Length + suffix.Length <= 200) return title + suffix;
        int length = 200 - suffix.Length - 3;
        if (char.IsHighSurrogate(title[length - 1])) length--;
        return title[..length].TrimEnd() + "..." + suffix;
    }
}
