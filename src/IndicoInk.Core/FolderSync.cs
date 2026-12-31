using System.Text;
using System.Text.Json;

namespace IndicoInk.Core;

public sealed record SyncFile(Guid Id, bool Conference, string? Body = null);
public sealed record RetiredBatch(Guid Id, string Digest, Guid[] Obsolete);
public enum PairingMode { Automatic, Preview, Create, Upgrade }
public sealed record FolderRequest(string Folder, Guid? Workspace,
    SyncFile[]? Publish = null, SyncFile[]? Read = null, bool List = false,
    PairingMode Pairing = PairingMode.Automatic, RetiredBatch[]? Retire = null);
public sealed record FolderResult(Guid Workspace, Guid[] Published, SyncFile[] Files, string? Error,
    int? IncompatibleVersion = null)
{
    public bool UpgradeRequired => IncompatibleVersion == 1;
}

public static class FolderSync
{
    private const int FileLimit = 25000;
    private const int TransferLimit = 8 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const string Format = "indicoink-native-folder";
    public const int CurrentVersion = 2;
    private sealed record Manifest(string Format, int Version, Guid Workspace);
    private static readonly JsonSerializerOptions ManifestOptions = new() { AllowDuplicateProperties = false };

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
        return ReadFile(input, limit);
    }

    private static string ReadFile(FileStream input, int limit)
    {
        if (input.Length > limit)
            throw new InvalidDataException("A sync file exceeds the supported size.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1)
            throw new InvalidDataException("A sync file changed while it was being read.");
        return Utf8.GetString(bytes);
    }

    private static Manifest ReadManifest(FileStream input, Guid? expected)
    {
        Manifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<Manifest>(ReadFile(input, 4096), ManifestOptions);
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or InvalidDataException)
        {
            throw new InvalidDataException("The shared library's workspace.json is invalid.", ex);
        }
        if (manifest is not { Format: Format, Version: > 0 } || manifest.Workspace == Guid.Empty)
            throw new InvalidDataException("The folder does not contain a valid IndicoInk workspace.json.");
        if (expected != null && manifest.Workspace != expected)
            throw new InvalidDataException("This folder belongs to a different sync library. Locate the original folder.");
        return manifest;
    }

    private static void Upgrade(string path, Guid workspace)
    {
        // Write and flush beside the original first. A failed upgrade must never
        // leave the manifest truncated or silently create a different workspace.
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, new Manifest(Format, CurrentVersion, workspace));
                output.Flush(flushToDisk: true);
            }
            CheckLink(path);
            using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete);
            var original = ReadManifest(source, workspace);
            if (original.Version == CurrentVersion) return;
            if (original.Version != 1)
                throw new InvalidDataException("The sync library version changed. Check the folder again.");
            File.Replace(temp, path, null);
        }
        finally { File.Delete(temp); }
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
            if (request.Pairing == PairingMode.Upgrade && (expected == null || expected == Guid.Empty))
                throw new InvalidDataException("Review the library before upgrading it.");
            if (!File.Exists(path) && request.Workspace == null)
            {
                if (Directory.EnumerateFileSystemEntries(request.Folder).Any())
                    throw new IOException("Choose an empty folder or an existing IndicoInk for Windows sync folder.");
                if (request.Pairing == PairingMode.Preview)
                    return new(Guid.Empty, [], [], null);
                var newManifest = new Manifest(Format, CurrentVersion, Guid.NewGuid());
                if (request.Pairing == PairingMode.Create)
                    expected = newManifest.Workspace;
                try { Publish(path, JsonSerializer.Serialize(newManifest)); }
                catch (IOException) when (request.Pairing == PairingMode.Automatic && File.Exists(path)) { }
            }
            else if (request.Pairing == PairingMode.Create)
                throw new IOException("The folder changed. Review the sync library before joining.");
            CheckLink(path);
            // Keep the identity/version stable throughout this local exchange.
            // A remote provider can still deliver a stale copy on another device.
            using var guard = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var manifest = ReadManifest(guard, expected);
            workspace = manifest.Workspace;
            if (manifest.Version == 1)
            {
                if (request.Pairing != PairingMode.Upgrade)
                    return new(workspace, [], [],
                        $"Sync stopped. This library uses version 1. Update IndicoInk on all devices, then upgrade the library to version {CurrentVersion}. Local changes stay queued.", 1);
                guard.Dispose();
                Upgrade(path, workspace);
                return new(workspace, [], [], null);
            }
            if (manifest.Version != CurrentVersion)
                return new(workspace, [], [],
                    $"Sync stopped. This library uses version {manifest.Version}. This app supports version {CurrentVersion}. Update IndicoInk and check again. Local changes stay queued.", manifest.Version);
            if (request.Pairing is PairingMode.Preview or PairingMode.Upgrade)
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
