using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace IndicoInk.Core;

public static class FolderWatch
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    // A null file requests reconciliation, including after a directory move or overflow.
    private sealed record Notice(SyncFile? File);

    public static async Task Run(string executable, string folder, Action<SyncFile?> changed,
        CancellationToken ct)
    {
        // The watcher belongs to its own process so a stalled provider cannot hold
        // up pairing, pause, exit, or the UI dispatcher.
        using var child = Process.Start(new ProcessStartInfo(executable, "--folder-sync-watch")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
        }) ?? throw new IOException("Could not start the folder watcher.");
        try
        {
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(folder).AsMemory(), ct)
                .ConfigureAwait(false);
            // The worker exits when its parent closes the pipe, including after a crash.
            using var readyTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readyTimeout.CancelAfter(TimeSpan.FromSeconds(10));
            if (await child.StandardOutput.ReadLineAsync(readyTimeout.Token).ConfigureAwait(false) != "ready")
                throw new IOException("The shared folder is unavailable to watch.");
            changed(null);
            while (await child.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                var notice = JsonSerializer.Deserialize<Notice>(line)
                    ?? throw new IOException("The folder watcher returned an empty notification.");
                changed(notice.File);
            }
            ct.ThrowIfCancellationRequested();
            throw new IOException("The folder watcher stopped.");
        }
        finally
        {
            if (!child.HasExited)
            {
                try { child.Kill(); }
                catch (InvalidOperationException) { }
            }
        }
    }

    public static async Task<int> RunWorker()
    {
        try
        {
            Console.InputEncoding = Utf8;
            Console.OutputEncoding = Utf8;
            var line = await Console.In.ReadLineAsync().ConfigureAwait(false);
            var folder = line == null ? null : JsonSerializer.Deserialize<string>(line);
            if (folder == null || new DirectoryInfo(folder).LinkTarget != null)
                return 1;
            var notices = Channel.CreateBounded<Notice>(128);
            int overflow = 0;
            void Signal(SyncFile? file)
            {
                if (!notices.Writer.TryWrite(new(file)))
                    Interlocked.Exchange(ref overflow, 1);
            }
            using var watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
            };
            static bool IsWatchDirectory(string? name) => name is "catalog" or "edits";
            void Changed(FileSystemEventArgs e, bool topologyChanged)
            {
                // Adding a file can also change its parent directory's write time.
                // Only a structural change to that directory needs a full scan.
                if (e.Name == "workspace.json" || (topologyChanged && IsWatchDirectory(e.Name)))
                {
                    Signal(null);
                    return;
                }
                var parts = e.Name?.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (parts is [var directory, var file] && IsWatchDirectory(directory)
                    && Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase)
                    && Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "D", out var id))
                    Signal(new(id, directory == "catalog"));
            }
            watcher.Created += (_, e) => Changed(e, topologyChanged: true);
            watcher.Changed += (_, e) => Changed(e, topologyChanged: false);
            watcher.Renamed += (_, e) =>
            {
                if (IsWatchDirectory(e.OldName) || e.OldName == "workspace.json")
                    Signal(null);
                Changed(e, topologyChanged: true);
            };
            watcher.Deleted += (sender, e) =>
            {
                if (e.Name is "catalog" or "edits" or "workspace.json")
                    Signal(null);
            };
            watcher.Error += (_, _) => notices.Writer.TryComplete();
            watcher.EnableRaisingEvents = true;
            Console.WriteLine("ready");
            using var stopped = new CancellationTokenSource();
            var parentClosed = Task.Run(async () =>
            {
                await Console.In.ReadToEndAsync().ConfigureAwait(false);
                stopped.Cancel();
            });
            try
            {
                await foreach (var notice in notices.Reader.ReadAllAsync(stopped.Token).ConfigureAwait(false))
                {
                    if (Interlocked.Exchange(ref overflow, 0) != 0)
                        Console.WriteLine(JsonSerializer.Serialize(new Notice(null)));
                    Console.WriteLine(JsonSerializer.Serialize(notice));
                }
            }
            catch (OperationCanceledException) when (stopped.IsCancellationRequested)
            {
                await parentClosed.ConfigureAwait(false);
            }
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            return 1;
        }
    }
}
