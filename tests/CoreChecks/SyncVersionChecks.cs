using System.Text.Json;
using IndicoInk.Core;

internal static class SyncVersionChecks
{
    private sealed record Manifest(string Format, int Version, Guid Workspace);

    internal static async Task Run(Conference conference, Book deck, Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("IndicoInk-version-");
        try
        {
            var folder = root.CreateSubdirectory("shared").FullName;
            var path = Path.Combine(folder, "workspace.json");
            var profile = Path.Combine(root.FullName, "profile");
            var created = FolderSync.Exchange(new(folder, null, Pairing: PairingMode.Create));
            var id = created.Workspace;
            var connection = new SyncConnection(folder, id);
            var current = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path))!;
            check(created.Error == null && current == new Manifest("indicoink-native-folder", 2, id)
                && id != Guid.Empty, "new libraries use v2, outside the v1 manifest acceptance rule");

            // Start with historical agenda and bookmark records. No v2-only fields.
            var book = deck with { Deck = Book.Notebook };
            SyncFile[] pending;
            using (var device = new Library(profile))
            {
                device.Save(conference);
                device.Bookmark(deck.Event, deck.Talk, true);
                device.ConnectSync(connection);
                var sent = FolderSync.Exchange(new(folder, id, Publish: [.. device.SyncOutbox(8)]));
                foreach (var key in sent.Published) device.PublishedSync(key);
                check(device.PendingSync == 0 && sent.Error == null, "seed history for upgrade");
                var reference = new SlideReference(deck.Deck, new string('a', 64), 8);
                var note = new Mark(Mark.NewId(), "#112233", 2, [new(.2f, .3f)], "offline",
                    Anchor: new NotebookAnchor(Guid.NewGuid(), reference));
                device.Change(device.Open(book), [new(1, null, note)]);
                pending = [.. device.SyncOutbox(8)];
            }
            var history = FolderSync.Exchange(new(folder, id, List: true)).Files;
            var first = history.First();
            var original = FolderSync.Exchange(new(folder, id, Read: [first])).Files.Single().Body!;
            var traffic = new FolderRequest(folder, id, Publish: pending, Read: history, List: true,
                Retire: [new(first.Id, "should never be checked", [])]);
            var upgrade = new FolderRequest(folder, id, Pairing: PairingMode.Upgrade);
            string Snapshot() => string.Join("\n", Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                .Order().Select(file => file + File.ReadAllText(file)));
            void Version(int version) =>
                File.WriteAllText(path, JsonSerializer.Serialize(current with { Version = version }));

            Version(1);
            var before = Snapshot();
            var preview = FolderSync.Exchange(new(folder, null, Pairing: PairingMode.Preview));
            var stopped = await FolderSync.Run(Environment.ProcessPath!, traffic, default);
            check(preview.UpgradeRequired && preview.Workspace == id && stopped.UpgradeRequired
                && stopped.Error != null && stopped.Files.Length == 0 && stopped.Published.Length == 0
                && Snapshot() == before, "v1 preview and canceled upgrade leave history and queued traffic untouched");
            check(FolderSync.Exchange(upgrade with { Workspace = null }).Error != null
                && FolderSync.Exchange(upgrade with { Workspace = Guid.NewGuid() }).Error!.Contains("different")
                && Snapshot() == before, "upgrade requires the previewed workspace identity");
            using (File.OpenRead(path))
                check(FolderSync.Exchange(upgrade).Error != null && Snapshot() == before,
                    "locked manifest leaves v1 intact without staging files");

            Version(3);
            before = Snapshot();
            var newer = FolderSync.Exchange(traffic);
            check(newer.IncompatibleVersion == 3 && newer.Error!.Contains("Update IndicoInk")
                && !newer.UpgradeRequired && newer.Files.Length == 0 && newer.Published.Length == 0
                && FolderSync.Exchange(upgrade).IncompatibleVersion == 3 && Snapshot() == before,
                "future version blocks reads, listing, publication, cleanup and downgrade");
            foreach (var invalid in new[] { "{", "{}", JsonSerializer.Serialize(current with { Version = 0 }),
                JsonSerializer.Serialize(current with { Format = "other" }) })
            {
                File.WriteAllText(path, invalid);
                var rejected = FolderSync.Exchange(upgrade);
                check(rejected.Error != null && rejected.IncompatibleVersion == null && File.ReadAllText(path) == invalid,
                    "invalid manifest is distinct from a version mismatch and cannot be upgraded");
            }
            Version(1);
            var upgraded = await FolderSync.Run(Environment.ProcessPath!, upgrade, default);
            check(upgraded.Error == null && upgraded.Workspace == id
                && JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path)) == current
                && FolderSync.Exchange(upgrade).Error == null
                && FolderSync.Exchange(new(folder, id, Read: [first])).Files.Single().Body == original,
                "confirmed v1 upgrade is repeatable and preserves the ID and shared history");

            using var reopened = new Library(profile);
            using var peer = new Library(Path.Combine(root.FullName, "peer"));
            peer.ConnectSync(connection);
            void SendAndReceive()
            {
                var result = FolderSync.Exchange(new(folder, id, Publish: [.. reopened.SyncOutbox(8)], List: true));
                foreach (var key in result.Published) reopened.PublishedSync(key);
                var files = FolderSync.Exchange(new(folder, id, Read: result.Files)).Files;
                peer.ImportSync(files.Select(f => (f.Id, f.Body!)).ToArray());
                while (peer.ImportSync([]) != 0) { }
            }
            check(reopened.SyncConnection == connection && reopened.PendingSync > 0
                && reopened.SyncOutbox(8).SequenceEqual(pending), "blocked edits survive restart");
            SendAndReceive();
            check(reopened.PendingSync == 0 && peer.Bookmarks(deck.Event).Contains(deck.Talk)
                && peer.NotebookMarks(peer.Open(book), 1).Single().Anchor?.Slide == 8,
                "upgraded devices exchange queued per-mark tags and historical bookmarks");
            reopened.DeleteEverywhere(deck.Event);
            SendAndReceive();
            check(peer.Get(deck.Event) == null, "v2 deletion reaches the upgraded peer");
        }
        finally { root.Delete(true); }
    }
}
