using IndicoInk;
using IndicoInk.Core;

internal static partial class Program
{
    private static async Task CheckPowerPoint(string folder, byte[] pdf)
    {
        var material = new Material("Talk.pptx", "https://indico.example/talk.pptx");
        var book = new Book("https://indico.example/event/9", "t", material.Url);
        var choices = new Queue<PowerPointChoice>(
            [PowerPointChoice.Cancel, PowerPointChoice.Convert, PowerPointChoice.Always]);
        int launches = 0, progress = 0;
        Slides Create(Library db) => new(db, new Network(_ => null, new Payload([1, 2])))
        {
            ConfirmPowerPoint = () => Task.FromResult(choices.Dequeue()),
            Report = message =>
            {
                if (message.Contains("PowerPoint")) progress++;
            },
            ConvertPresentation = (_, target) =>
            {
                if (++launches != progress) throw new Exception("Missing PowerPoint conversion progress.");
                return File.WriteAllBytesAsync(target, pdf);
            }
        };
        string FileName(int i) => Path.Combine(folder, $"{i}.pdf");
        using (var db = new Library(folder))
        {
            var slides = Create(db);
            try
            {
                await slides.FetchTo(book, material, FileName(0), default);
                throw new Exception("Expected cancellation.");
            }
            catch (OperationCanceledException) { }
            if (launches != 0 || progress != 0 || Directory.EnumerateFiles(folder, "*.pptx").Any())
                throw new Exception("Cancel started PowerPoint or left the download behind.");
            await slides.FetchTo(book, material, FileName(1), default);
            await slides.FetchTo(book, material, FileName(1), default); // already cached
            await slides.FetchTo(book, material, FileName(2), default);
            if (choices.Count != 0 || launches != 2)
                throw new Exception("Only an explicit opt-in should suppress the next prompt.");
        }
        using (var reopened = new Library(folder))
            await Create(reopened).FetchTo(book, material, FileName(3), default);
        if (launches != 3 || progress != 3)
            throw new Exception("Expected progress on the remembered conversion.");
        try
        {
            Slides.RequirePowerPoint(null);
            throw new Exception("Expected a missing PowerPoint error.");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("Install Microsoft PowerPoint")) { }
        Console.WriteLine("PASS missing PowerPoint installation guidance.");
        Console.WriteLine("PASS PowerPoint cancel, convert, cached reuse, remembered consent and progress after restart.");
    }
}
