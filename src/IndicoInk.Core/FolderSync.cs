using System.Text;
using System.Text.Json;

namespace IndicoInk.Core;

public sealed record SyncFile(Guid Id, bool Conference, string? Body = null);
public sealed record RetiredBatch(Guid Id, string Digest, Guid[] Obsolete);
public enum PairingMode { Automatic, Preview, Create }
public sealed record FolderRequest(string Folder, Guid? Workspace,
    SyncFile[]? Publish = null, SyncFile[]? Read = null, bool List = false,
    PairingMode Pairing = PairingMode.Automatic, RetiredBatch[]? Retire = null);
public sealed record FolderResult(Guid Workspace, Guid[] Published, SyncFile[] Files, string? Error);

public static class FolderSync
{
    private const int FileLimit = 25000;
    private const int TransferLimit = 8 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private sealed record Manifest(string Format, int Version, Guid Workspace);

    // Discovery owns ordering and deduplication. Failed reads remain in the queue.
    public static SyncFile[] NextBatch(ReadOnlySpan<SyncFile> pending, Guid? lastRead)
    {
        var start = 0;
        if (lastRead is Guid cursor)
        {
            for (var i = 0; i < pending.Length; i++)
            {
                if (pending[i].Id != cursor)
                    continue;
                start = i + 1;
                break;
            }
        }
        var batch = new SyncFile[Math.Min(8, pending.Length)];
        for (var i = 0; i < batch.Length; i++)
        {
            if (start == pending.Length)
                start = 0;
            batch[i] = pending[start++];
        }
        return batch;
    }

    public static void CheckLocation(string profile, string folder)
    {
        static string Prefix(string path) =>
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;
        var local = Prefix(profile);
        var shared = Prefix(folder);
        if (local.StartsWith(shared, StringComparison.OrdinalIgnoreCase)
            || shared.StartsWith(local, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a dedicated folder outside the local IndicoInk data folder.");
    }

    private static string DirectoryFor(string folder, bool conference) =>
        Path.Combine(folder, conference ? "catalog" : "edits");

    private static string PathFor(string folder, SyncFile file) =>
        Path.Combine(DirectoryFor(folder, file.Conference), file.Id.ToString("D") + ".json");

    private static void CheckLink(string path)
    {
        if (new FileInfo(path).LinkTarget != null)
            throw new IOException("The sync location contains a symbolic link or junction.");
    }

    private static string ReadFile(string path, int limit)
    {
        CheckLink(path);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > limit)
            throw new InvalidDataException("A sync file exceeds the supported size.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1)
            throw new InvalidDataException("A sync file changed while it was being read.");
        return Utf8.GetString(bytes);
    }

    private static void Publish(string path, string body)
    {
        if (!File.Exists(path))
        {
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(Utf8.GetBytes(body));
                    output.Flush(flushToDisk: true);
                }
                try { File.Move(temp, path); }
                catch (IOException) when (File.Exists(path)) { }
            }
            finally { File.Delete(temp); }
        }
        if (ReadFile(path, TransferLimit) != body)
            throw new IOException("The folder has different content under an existing sync filename.");
    }

    // Shared files are immutable. Publish survivors under a deterministic new
    // filename before removing the original, even if two peers clean up at once.
    private static void Retire(string folder, bool conference, RetiredBatch retired)
    {
        var path = PathFor(folder, new(retired.Id, conference));
        if (!File.Exists(path))
            return;
        var body = ReadFile(path, TransferLimit);
        if (Links.Hash(body) != retired.Digest)
            throw new InvalidDataException("A shared change was modified. History cleanup stopped.");
        var batch = JsonSerializer.Deserialize<SyncBatch>(body);
        if (batch == null || batch.Id != retired.Id)
            throw new InvalidDataException("Unexpected sync file during cleanup.");
        var remaining = batch.Records.Where(r => !retired.Obsolete.Contains(r.Id)).ToArray();
        if (remaining.Length > 0)
        {
            var replacement = batch with { Records = remaining };
            var id = new Guid(Links.Hash(JsonSerializer.Serialize(replacement))[..32]);
            var encoded = JsonSerializer.Serialize(replacement with { Id = id });
            if (Utf8.GetByteCount(encoded) > TransferLimit)
                throw new InvalidDataException("Cannot safely repack a shared change.");
            Publish(PathFor(folder, new(id, conference)), encoded);
        }
        File.Delete(path);
    }

    public static FolderResult Exchange(FolderRequest request)
    {
        var sent = new List<Guid>();
        var found = new List<SyncFile>();
        string? error = null;
        var workspace = Guid.Empty;
        try
        {
            if (!Directory.Exists(request.Folder))
                throw new DirectoryNotFoundException("The paired folder is unavailable.");
            CheckLink(request.Folder);
            var path = Path.Combine(request.Folder, "workspace.json");
            var expected = request.Workspace;
            if (!File.Exists(path) && request.Workspace == null)
            {
                if (Directory.EnumerateFileSystemEntries(request.Folder).Any())
                    throw new IOException("Choose an empty folder or an existing IndicoInk for Windows sync folder.");
                if (request.Pairing == PairingMode.Preview)
                    return new(Guid.Empty, [], [], null);
                var newManifest = new Manifest("indicoink-native-folder", 1, Guid.NewGuid());
                if (request.Pairing == PairingMode.Create)
                    expected = newManifest.Workspace;
                try { Publish(path, JsonSerializer.Serialize(newManifest)); }
                catch (IOException) when (request.Pairing == PairingMode.Automatic && File.Exists(path)) { }
            }
            else if (request.Pairing == PairingMode.Create)
                throw new IOException("The folder changed. Review the sync library before joining.");
            var manifest = JsonSerializer.Deserialize<Manifest>(ReadFile(path, 4096));
            if (manifest is not { Format: "indicoink-native-folder", Version: 1 }
                || manifest.Workspace == Guid.Empty || (expected != null && expected != manifest.Workspace))
                throw new InvalidDataException("This folder belongs to a different sync library or format.");
            workspace = manifest.Workspace;
            if (request.Pairing == PairingMode.Preview)
                return new(workspace, [], [], null);
            foreach (bool conference in new[] { true, false })
            {
                var directory = DirectoryFor(request.Folder, conference);
                CheckLink(directory);
                Directory.CreateDirectory(directory);
                foreach (var retired in request.Retire ?? [])
                    Retire(request.Folder, conference, retired);
                foreach (var file in (request.Publish ?? []).Where(f => f.Conference == conference))
                {
                    try
                    {
                        if (file.Body == null || Utf8.GetByteCount(file.Body) > TransferLimit)
                            throw new InvalidDataException("A local change is too large to publish.");
                        Publish(PathFor(request.Folder, file), file.Body);
                        sent.Add(file.Id);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        error ??= ex.Message;
                    }
                }
                if (!request.List)
                    continue;
                int entries = 0;
                foreach (var file in Directory.EnumerateFileSystemEntries(directory))
                {
                    if (++entries > FileLimit)
                        throw new IOException("The sync folder is above its supported file count.");
                    if (Path.GetExtension(file) == ".json"
                        && Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "D", out var id))
                        found.Add(new(id, conference));
                }
            }
            var remaining = TransferLimit;
            foreach (var file in request.Read ?? [])
            {
                try
                {
                    var filePath = PathFor(request.Folder, file);
                    CheckLink(filePath);
                    var length = new FileInfo(filePath).Length;
                    if (length <= TransferLimit && length > remaining)
                        break;
                    var body = ReadFile(filePath, remaining);
                    remaining -= Utf8.GetByteCount(body);
                    found.Add(file with { Body = body });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException or InvalidDataException)
                {
                    error ??= ex.Message;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            error ??= ex.Message;
        }
        return new(workspace, [.. sent], [.. found], error);
    }

    public static int RunWorker()
    {
        Console.InputEncoding = Utf8;
        Console.OutputEncoding = Utf8;
        var request = JsonSerializer.Deserialize<FolderRequest>(Console.In.ReadToEnd());
        if (request == null)
            return 1;
        Console.Write(JsonSerializer.Serialize(Exchange(request)));
        return 0;
    }

    public static async Task<FolderResult> Run(string executable, FolderRequest request, CancellationToken ct)
    {
        using var worker = new SyncWorker(executable, "--folder-sync-worker", Utf8);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        using var stop = token.Register(worker.Stop);
        try
        {
            var response = worker.Output.ReadToEndAsync(token);
            await worker.Input.WriteAsync(JsonSerializer.Serialize(request).AsMemory(), token)
                .ConfigureAwait(false);
            worker.Input.Close();
            await worker.Child.WaitForExitAsync(token).ConfigureAwait(false);
            var body = await response.ConfigureAwait(false);
            if (worker.Child.ExitCode != 0 || body.Length == 0)
                throw new IOException("The folder sync worker stopped unexpectedly.");
            return JsonSerializer.Deserialize<FolderResult>(body)
                ?? throw new IOException("The folder sync worker returned an empty response.");
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException("The sync folder did not respond. IndicoInk will retry.");
        }
    }
}
