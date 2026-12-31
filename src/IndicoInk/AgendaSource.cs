using IndicoInk.Core;

namespace IndicoInk;

internal static class AgendaSource
{
    // A webpage saved through AI fallback may share its parent event with an Indico agenda.
    internal static Conference? Saved(Library db, Uri url, Uri? parent) =>
        db.Get(url.AbsoluteUri) ?? (parent != null && parent != url ? db.Get(parent.AbsoluteUri) : null);

    internal static string Indicator(Conference agenda) => agenda.Web ? "AI-extracted agenda" : "";
    internal static string RefreshLabel(Conference agenda) => agenda.Web ? "Refresh agenda using AI…" : "Refresh agenda";
}
