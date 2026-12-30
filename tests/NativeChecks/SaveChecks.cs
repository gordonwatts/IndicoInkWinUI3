using System.Text;
using IndicoInk;
using IndicoInk.Core;

internal static class SaveChecks
{
    internal static async Task Run(string root)
    {
        await ExportChecks.Run(root);
        var directory = Directory.CreateDirectory(Path.Combine(root, "desktop saves")).FullName;
        var path = Path.Combine(directory, "output.md");
        var uri = new Uri("https://indico.example/slide-link.md");
        byte[] download = [0, 255, 1, 2, 3];
        const string markdown = "# Slides — λ\r\n\r\nA complete note";
        var exported = Encoding.UTF8.GetBytes(markdown);

        void CheckFiles(byte[]? expected)
        {
            var files = Directory.GetFileSystemEntries(directory);
            if (expected == null ? files.Length != 0
                : files.Length != 1 || files[0] != path || !File.ReadAllBytes(path).SequenceEqual(expected))
                throw new Exception("Unexpected destination bytes or leftover temporary file.");
        }

        async Task Expect<T>(Func<Task> save, byte[]? original) where T : Exception
        {
            try { await save(); }
            catch (T)
            {
                CheckFiles(original);
                return;
            }
            throw new Exception($"Expected {typeof(T).Name} from a failed save.");
        }

        Task Fail() => DesktopSave.Markdown(path, async output =>
        {
            await output.WriteAsync("partial");
            await output.FlushAsync();
            throw new InvalidDataException("Interrupted after partial output.");
        }, default);
        Task Download(Stream input, CancellationToken ct = default) =>
            DesktopSave.Download(path, new Network(_ => null, new Response(input)), uri, null, ct);

        await Expect<InvalidDataException>(Fail, null);
        await Download(new MemoryStream(download));
        CheckFiles(download);
        await Expect<InvalidDataException>(Fail, download);
        await DesktopSave.Markdown(path, output => output.WriteAsync(markdown), default);
        CheckFiles(exported);

        using (var io = new CancellationTokenSource())
            await Expect<OperationCanceledException>(() => Download(new CancelAfterChunk(download, io), io.Token), exported);
        using (var cancelled = new CancellationTokenSource())
            await Expect<OperationCanceledException>(() => DesktopSave.Markdown(path, async output =>
            {
                await output.WriteAsync("all content written");
                cancelled.Cancel();
            }, cancelled.Token), exported);

        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try
            {
                await Download(new MemoryStream(download));
                throw new Exception("A locked destination was replaced.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                CheckFiles(exported);
            }
        }
        await Download(new MemoryStream(download));
        CheckFiles(download);
        Console.WriteLine("PASS desktop downloads and Markdown preserve files on failure, cancellation and locked replacement.");
    }

    private sealed class Response(Stream data) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage { Content = new StreamContent(data) });
    }

    private sealed class CancelAfterChunk(byte[] data, CancellationTokenSource cancel) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            // The download loop has already written the first chunk to the sibling file.
            if (Position > 0)
                cancel.Cancel();
            return base.ReadAsync(buffer[..1], ct);
        }
    }
}
