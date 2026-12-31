using System.Runtime.InteropServices;
using IndicoInk.Core;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace IndicoInk;

internal enum PowerPointChoice { Cancel, Convert, Always }

internal sealed class Slides(Library library, Network network,
    Func<Uri, Stream, CancellationToken, Task>? verifyPdf = null)
{
    internal const string GoogleDownload = "Downloading a PDF copy from Google Slides…";
    internal Action<string>? Report { get; init; }
    internal Func<Task<PowerPointChoice>>? ConfirmPowerPoint { get; init; }
    internal Func<string, string, Task> ConvertPresentation { get; init; } = ConvertPowerPoint;

    public async Task<string> Fetch(
        Book book,
        Material material,
        CancellationToken ct,
        Action<long, long?>? progress = null,
        Action? downloaded = null
    )
    {
        var path = library.CachePath(book);
        if (File.Exists(path))
        {
            if (book.Version == null && library.CachedVersion(book) == null)
            {
                var hash = await Library.PdfHash(path, ct);
                library.BindCachedBook(book, path, hash, adoptLegacy: true);
                return library.CachePath(book);
            }
            return path;
        }
        if (book.Version == Book.UnknownVersion)
            throw new FileNotFoundException("The original PDF version is unknown.");
        var candidate = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            await FetchTo(book, material, candidate, ct, progress, downloaded);
            var hash = await Library.PdfHash(candidate, ct);
            if (book.Version != null && book.Version != hash)
                throw new InvalidDataException("The source now provides a different PDF. Open the preserved annotations without the PDF from Materials and details.");
            library.BindCachedBook(book, candidate, hash, select: book.Version == null);
            return library.CachePath(book with { Version = hash });
        }
        finally
        {
            File.Delete(candidate);
        }
    }

    // A cached reference is optional. Never bind a legacy notebook to bytes that
    // the native renderer cannot open, or let those bytes prevent notebook access.
    public static async Task<PdfDocument?> TryOpenReference(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var document = await Open(path);
            return document.PageCount == 0 ? null : document;
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            return null;
        }
    }

    public async Task RepairReference(Book book, Material material, CancellationToken ct)
    {
        var path = library.CachePath(book);
        var candidate = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            await FetchTo(book, material, candidate, ct);
            var hash = await Library.PdfHash(candidate, ct);
            ct.ThrowIfCancellationRequested();
            if (book.Version == null)
                library.BindCachedBook(book, candidate, hash);
            else if (book.Version == hash)
                File.Move(candidate, path, overwrite: true);
            else
                throw new InvalidDataException("The available PDF differs from the original reference. Your notebook is unchanged.");
        }
        finally
        {
            File.Delete(candidate);
        }
    }

    public async Task<string> FetchTo(
        Book book,
        Material material,
        string path,
        CancellationToken ct,
        Action<long, long?>? progress = null,
        Action? downloaded = null
    )
    {
        if (File.Exists(path))
            return path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // The Windows PDF loader must also open the staging file under long cache paths.
        var temp = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N"));
        var input =
            temp
            + (
                material.IsPowerPoint && !material.IsGoogle
                    ? (
                        material.Url.EndsWith(".ppt", StringComparison.OrdinalIgnoreCase)
                            ? ".ppt"
                            : ".pptx"
                    )
                    : ".pdf"
            );
        var converted = temp + ".converted.pdf";
        try
        {
            var export = Links.GoogleExport(material.Url);
            if (export != null)
                Report?.Invoke(GoogleDownload);
            var url = export
                ?? Links.Web(material.Url)
                ?? throw new InvalidDataException("Unsupported slide URL.");
            await using (
                var file = new FileStream(
                    input,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    65536,
                    true
                )
            )
            {
                try
                {
                    await network.Read(url, Links.Event(book.Event), file, 500_000_000, ct, progress);
                }
                catch (BrowserVerificationException challenge) when (verifyPdf != null
                    && challenge.Resource == url && url.Scheme == "https"
                    && !material.IsPowerPoint && !material.IsGoogle
                    && Links.Event(book.Event)?.Authority == url.Authority)
                {
                    // Keep the same staging, validation and revision checks as a direct GET.
                    await verifyPdf(url, file, ct);
                }
            }
            downloaded?.Invoke();
            if (!input.EndsWith(".pdf"))
            {
                const string preference = "convertPowerPointWithoutAsking";
                ct.ThrowIfCancellationRequested();
                if (!library.Setting<bool>(preference))
                {
                    var choice = ConfirmPowerPoint == null ? PowerPointChoice.Cancel : await ConfirmPowerPoint();
                    ct.ThrowIfCancellationRequested();
                    if (choice == PowerPointChoice.Cancel)
                        throw new OperationCanceledException();
                    if (choice == PowerPointChoice.Always)
                        library.Setting(preference, true);
                }
                Report?.Invoke("Converting presentation to PDF with Microsoft PowerPoint…");
                await ConvertPresentation(input, converted);
                ct.ThrowIfCancellationRequested();
                Report?.Invoke("Opening converted PDF…");
            }
            var ready = File.Exists(converted) ? converted : input;
            var pdf = await Open(ready);
            if (pdf.PageCount == 0)
                throw new InvalidDataException("The downloaded slide deck is empty.");
            ct.ThrowIfCancellationRequested();
            try
            {
                File.Move(ready, path);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Another completed download published the same deck first.
            }
            return path;
        }
        finally
        {
            File.Delete(input);
            File.Delete(converted);
        }
    }

    internal static Type RequirePowerPoint(Type? registered) =>
        registered ?? throw new InvalidOperationException(
            "Install Microsoft PowerPoint to convert this presentation to PDF.");

    private static Task ConvertPowerPoint(string source, string target)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            dynamic? app = null,
                decks = null,
                deck = null;
            try
            {
                var type = RequirePowerPoint(Type.GetTypeFromProgID("PowerPoint.Application"));
                app = Activator.CreateInstance(type)!;
                var security = app.AutomationSecurity;
                try
                {
                    app.AutomationSecurity = 3;
                    decks = app.Presentations;
                    deck = decks.Open(source, -1, 0, 0);
                }
                finally
                {
                    app.AutomationSecurity = security;
                }
                deck.SaveAs(target, 32);
                done.SetResult();
            }
            catch (COMException e) when (app == null)
            {
                done.TrySetException(new InvalidOperationException(
                    "Could not start Microsoft PowerPoint. Check that desktop PowerPoint is installed and can open on this device.", e));
            }
            catch (Exception e)
            {
                done.TrySetException(e);
            }
            finally
            {
                if (deck != null)
                {
                    try
                    {
                        deck.Close();
                    }
                    catch (COMException) { }
                    Marshal.FinalReleaseComObject(deck);
                }
                if (decks != null)
                    Marshal.FinalReleaseComObject(decks);
                if (app != null)
                    Marshal.FinalReleaseComObject(app);
            }
        })
        {
            IsBackground = true,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    public static async Task<PdfDocument> Open(string path) =>
        await PdfDocument.LoadFromFileAsync(
            await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path))
        );

    public static bool HasPage(PdfDocument pdf, int number) =>
        number >= 1 && number <= pdf.PageCount;

    public static async Task<InMemoryRandomAccessStream> Render(
        PdfDocument pdf,
        int number,
        uint width
    )
    {
        if (!HasPage(pdf, number))
            throw new ArgumentOutOfRangeException(nameof(number), $"Slide {number} is outside this {pdf.PageCount}-page PDF.");
        using var page = pdf.GetPage((uint)number - 1);
        var stream = new InMemoryRandomAccessStream();
        try
        {
            await page.RenderToStreamAsync(
                stream,
                new PdfPageRenderOptions
                {
                    DestinationWidth = width,
                    BitmapEncoderId = BitmapEncoder.PngEncoderId,
                    BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255),
                    IsIgnoringHighContrast = true,
                }
            );
            stream.Seek(0);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }
}
