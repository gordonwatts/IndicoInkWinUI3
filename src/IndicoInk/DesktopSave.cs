using System.Text;
using IndicoInk.Core;

namespace IndicoInk;

internal static class DesktopSave
{
    internal static Task Download(string path, Network network, Uri uri, Uri? origin, CancellationToken ct) =>
        Replace(path, async temp =>
        {
            await using var stream = File.Create(temp);
            await network.Read(uri, origin, stream, 500_000_000, ct);
        });

    internal static Task Markdown(string path, Func<TextWriter, Task> write, CancellationToken ct) =>
        Replace(path, async temp =>
        {
            await using (var output = new StreamWriter(temp, false, new UTF8Encoding(false)))
                await write(output);
            ct.ThrowIfCancellationRequested();
        });

    private static async Task Replace(string destination, Func<string, Task> write)
    {
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await write(temp);
            File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
