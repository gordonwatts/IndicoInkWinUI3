namespace IndicoInk.Core;

public static class ConferencePresentations
{
    public static IEnumerable<(Talk Talk, Material Deck)> CurrentPresentations(this Conference conference) =>
        conference.Talks.Where(t => !t.Archived)
            .SelectMany(t => t.Materials.Where(m => m.IsSlide && !m.Archived).Select(m => (t, m)));
}

public sealed partial class Library
{
    public bool AvailableOffline(Book book)
    {
        var path = VersionPath(book, book.Version ?? CachedVersion(book), migrate: false);
        if (!File.Exists(path))
            return false;
        try
        {
            // Downloads are validated before caching. Check readability and reject
            // empty or replaced files without rendering every page on a Library visit.
            using var file = File.OpenRead(path);
            Span<byte> header = stackalloc byte[1024];
            return header[..file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false)].IndexOf("%PDF-"u8) >= 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
