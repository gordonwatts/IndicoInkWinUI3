using IndicoInk;
using IndicoInk.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

internal static class ReaderSearchChecks
{
    internal static void Run(string folder)
    {
        using var db = new Library(folder);
        const string url = "https://example.org/event/12";
        const string deck = "https://example.org/talk.pdf";
        db.Save(new(url, "Test", "", "UTC", [new("t", "Talk", "", "", "", "", "", "", [new("Slides", deck)])]));
        long slides = db.Open(new(url, "t", deck)), notes = db.Open(new(url, "t", Book.Notebook));
        db.Change(slides, [
            new(1, null, new("ink", "#111111", 1, [new(.1f, .5f)])),
            new(2, null, new("card", "#111111", 1, [new(.2f, .6f)], "Nebula annotation")),
            new(3, null, new("outside", "#111111", 1, [new(.1f, .3f)], "Nebula orphan"))
        ]);
        db.Change(notes, [new(4, null, new("card", "#111111", 1, [new(.2f, .7f)], "Nebula notebook"))]);
        using var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        builder.AddPage(600, 400).AddText("Nebula discovery", 18, new(15, 60), font);
        builder.AddPage(600, 400).DrawRectangle(new(30, 30), 50, 50);
        var file = Path.Combine(folder, "slides.pdf");
        File.WriteAllBytes(file, builder.Build());
        var deckIndex = ReaderSearch.Read(folder, slides, false, file, 2, default);
        var bookIndex = ReaderSearch.Read(folder, notes, true, file, 4, default);
        if (deckIndex.Incomplete || deckIndex.Find(" NEBULA ").ToArray() is not
            [{ Page: 1, At: null }, { Page: 2, At.Y: .6f }]
            || bookIndex.Find("nebula").ToArray() is not [{ Page: 4, At.Y: .7f }]
            || deckIndex.Find("notebook").Any() || bookIndex.Find("discovery").Any()
            || deckIndex.Find("ink").Any() || deckIndex.Find(" ").Any())
            throw new Exception("Reader search returned the wrong scope or navigation target.");
        File.WriteAllText(file, "broken");
        var damaged = ReaderSearch.Read(folder, slides, false, file, 2, default);
        if (!damaged.Incomplete || damaged.Find("annotation").Single().Page != 2)
            throw new Exception("PDF extraction failure hid typed notes.");
        Console.WriteLine("PASS local slide text, typed annotations and notebook search with exact page targets.");
    }
}
