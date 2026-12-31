using IndicoInk;
using IndicoInk.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

internal static class BuildDetectorChecks
{
    public static async Task Run(string temp)
    {
        foreach (var lastPage in new[] { 6, 4 })
        {
            using var pdf = new PdfDocumentBuilder();
            var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
            pdf.AddPage(640, 360).AddText("Introduction", 28, new(40, 290), font);
            for (int count = 1; count <= 3; count++)
            {
                var slide = pdf.AddPage(640, 360);
                slide.AddText("Method", 28, new(40, 290), font);
                for (int i = 1; i <= count; i++)
                    slide.AddText($"- Step {i}", 24, new(50, 275 - 55 * i), font);
            }
            if (lastPage == 6)
            {
                // The new plot adds far more pixels than the old bullet list loses.
                var results = pdf.AddPage(640, 360);
                results.AddText("Results", 28, new(40, 290), font);
                results.DrawRectangle(new(165, 30), 440, 230, 1, fill: true);
                pdf.AddPage(640, 360).AddText("Conclusion", 28, new(40, 290), font);
            }
            var path = Path.Combine(temp, $"builds-{lastPage}.pdf");
            await File.WriteAllBytesAsync(path, pdf.Build());
            var stamp = new FileInfo(path);
            var legacy = "builds/" + Links.Hash(stamp.FullName + stamp.Length + "|" + stamp.LastWriteTimeUtc.Ticks);
            if (Links.BuildCacheKey(stamp) == legacy)
                throw new Exception("Stale build classifications are still reusable.");

            var hidden = await BuildDetector.Detect(await Slides.Open(path), () => Task.CompletedTask);
            if (!hidden.SequenceEqual([2, 3]))
                throw new Exception($"Unexpected hidden pages in {lastPage}-page PDF: {string.Join(", ", hidden)}");
            // The menu and both step directions use the same visible pages.
            var visible = Enumerable.Range(1, lastPage).Except(hidden).ToArray();
            if (!visible.SequenceEqual(lastPage == 6 ? [1, 4, 5, 6] : new[] { 1, 4 })
                || !visible.Reverse().SequenceEqual(lastPage == 6 ? [6, 5, 4, 1] : new[] { 4, 1 }))
                throw new Exception("Completed slide missing from collapsed sequence.");
        }
        Console.WriteLine("PASS incremental builds preserve completed slides before results and at EOF.");
    }
}
