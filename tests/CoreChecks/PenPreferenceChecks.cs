using IndicoInk.Core;

internal static class PenPreferenceChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var slide = new Book("event", "talk", "deck", "version");
        var notebook = slide with { Deck = Book.Notebook, Version = null };
        var black = new PenSettings(0, .5f);
        var red = new PenSettings(1, 8);
        var legacy = new PenSettings(3, 2.5f);
        var folder = Directory.CreateTempSubdirectory("IndicoInk-pens-");
        try
        {
            using (var db = new Library(folder.FullName))
            {
                db.Setting("preferences", new { legacy.ColorIndex, legacy.Thickness });
                var prefs = db.Setting<Preferences>("preferences")!;
                check(!prefs.ReferencePenHintShown && prefs.PenFor(slide) == legacy && prefs.PenFor(notebook) == legacy,
                    "both pens inherit the pre-upgrade pen until first use");
                check(prefs.WithPen(notebook, black).PenFor(slide) == legacy,
                    "changing notebook pen first preserves the original slide pen");
                prefs = prefs.WithPen(slide, red);
                check(prefs.PenFor(notebook) == legacy, "changing the reference pen first preserves the notebook pen");
                prefs = prefs.WithPen(notebook, black);
                db.Setting("preferences", prefs with { ReferencePenHintShown = true });
            }

            using var reopened = new Library(folder.FullName);
            var saved = reopened.Setting<Preferences>("preferences")!;
            check(saved.ReferencePenHintShown && saved.PenFor(notebook) == black && saved.PenFor(slide) == red
                && saved.PenFor(slide with { Deck = "other" }) == red,
                "reopened notebooks, reference slides and reader slides retain their pens and first-use state");
            var updated = saved.WithPen(slide, red with { Thickness = 4 });
            check(updated.PenFor(slide) == new PenSettings(1, 4) && updated.PenFor(notebook) == black,
                "changing just slide thickness keeps both colors and notebook thickness");
        }
        finally { folder.Delete(true); }
    }
}
