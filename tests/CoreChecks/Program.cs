using System.Net;
using System.Text;
using IndicoInk.Core;

if (args is ["--folder-sync-worker"])
{
    Environment.ExitCode = FolderSync.RunWorker();
    return;
}

if (args is ["--sync-benchmark"])
{
    SyncBatchChecks.Benchmark();
    return;
}

if (args is ["--public", var publicUrl])
{
    var source = Links.Event(publicUrl)
        ?? throw new ArgumentException("Expected an HTTPS Indico event.");
    var conference = await new Network(_ => null).Event(source, default);
    Console.WriteLine(
        $"{conference.Title}: {conference.Talks.Count} talks, {conference.Talks.Sum(t => t.Materials.Count)} materials."
    );
    if (conference.Talks.Count == 0)
        throw new InvalidDataException("Expected a populated agenda.");
    return;
}
if (args is ["--credentials"])
{
    var name = "test/" + Guid.NewGuid().ToString("N");
    try
    {
        Credentials.Save(name, "test-only");
        if (Credentials.Read(name) != "test-only" || !Credentials.Targets().Contains(name))
            throw new Exception("Credential round trip failed.");
    }
    finally
    {
        Credentials.Delete(name);
    }
    if (Credentials.Read(name) != null)
        throw new Exception("Credential deletion failed.");
    Console.WriteLine("PASS Windows Credential Manager write, read, list and delete.");
    return;
}
if (args is ["--verify-pen", var penFolder])
{
    using var store = new Library(penFolder);
    var testDeck = store.Open(new("https://indico.example/event/1", "1", "https://indico.example/files/slides.pdf"));
    var stroke = store.Marks(testDeck, 1).Single();
    var points = stroke.Points;
    if (stroke.Text != null || points.Count < 3 || points[0].Y - points.Min(p => p.Y) < .04 ||
        points.Max(p => p.Pressure) - points.Min(p => p.Pressure) < .1)
        throw new Exception("Expected one continuous, pressure-varying pen stroke.");
    Console.WriteLine("PASS continuous pen stroke persisted with varying pressure.");
    return;
}
if (args is ["--seed-fnal", var fnalFolder])
{
    // Reproduce the agenda click without depending on an independent metadata request.
    const string conferenceUrl = "https://indico.fnal.gov/event/65068";
    const string talkUrl = conferenceUrl + "/contributions/309340/";
    using var store = new Library(fnalFolder);
    var attachment = new Material("TaoHan.pdf", talkUrl + "attachments/185684/255690/TaoHan.pdf", "application/pdf");
    store.Save(new(conferenceUrl, "FNAL public PDF check", "", "UTC",
        [new("309340", "Tao Han", "", "", "", "2026-01-01 10:00", "", talkUrl, [attachment])]));
    return;
}
if (args is ["--seed" or "--seed-navigator" or "--seed-list", var folder, var pdf])
{
    using var store = new Library(folder);
    var fixture = new Material(
        "Conference slides",
        "https://indico.example/files/slides.pdf",
        "application/pdf"
    );
    var session = new Talk(
        "1",
        "Tracking workshop",
        "A. Speaker",
        "Computing",
        "Hall A",
        "2026-11-24 10:00",
        "2026-11-24 11:00",
        "https://indico.example/event/1/contributions/1/",
        [fixture]
    );
    if (args[0] == "--seed-navigator" && Environment.GetEnvironmentVariable("INDICOINK_TEST_DECK") is string otherDeck)
        session.Materials.Add(new Material("Supplementary slides", otherDeck, "application/pdf"));
    var meeting = new Conference(
        "https://indico.example/event/1",
        "Native test conference",
        "November 24–25, 2026",
        "America/Los_Angeles",
        [
            session,
            session with { Id = "2", Title = "Calibration across detector systems", Session = "Instrumentation",
                Room = "Hall B", Speaker = "M. Laurent", Materials = [] },
            session with { Id = "3", Title = "Open data for the next run", Session = "Open science",
                Room = "Hall C", Speaker = "S. Chen", Materials = [] },
            session with { Id = "4", Title = "Tracking performance discussion", Speaker = "J. Evans",
                Start = "2026-11-24 11:00", End = "2026-11-24 11:30", Materials = [] },
            session with { Id = "5", Title = "Next-day roundtable", Start = "2026-11-25 09:00",
                End = "2026-11-25 10:00", Speaker = "R. Singh", Materials = [] }
        ]
    );
    if (args[0] == "--seed-list")
    {
        var talks = Enumerable.Range(1, 60).Select(i => session with
        {
            Id = $"list{i}", Title = $"List test {i:D2}", Materials = [],
            Start = $"2026-11-24 12:{i - 1:D2}", End = "2026-11-24 13:00"
        }).ToList();
        store.Save(meeting with { Talks = talks });
        foreach (var item in talks)
        {
            store.Bookmark(meeting.Url, item.Id, true);
            var notes = store.Open(new(meeting.Url, item.Id, Book.Notebook));
            store.Change(notes, [new(1, null, new Mark(Mark.NewId(), "#111111", 2,
                [new(.2f, .3f)], item.Title))]);
        }
        return;
    }
    store.Save(meeting);
    store.Setting("saveDirectory", folder);
    var target = store.CachePath(new(meeting.Url, session.Id, fixture.Url));
    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
    File.Copy(pdf, target, true);
    if (args[0] == "--seed-navigator")
    {
        var key = new Book(meeting.Url, session.Id, fixture.Url);
        store.BindCachedBook(key, target, await Library.PdfHash(target, default), adoptLegacy: true);
        var stamp = new FileInfo(store.CachePath(key));
        // Two consecutive builds let the smoke test distinguish a targeted
        // reveal from accidentally turning on every page.
        store.Setting(Links.BuildCacheKey(stamp),
            new[] { 20, 21 });
        var deck = store.Open(key);
        foreach (var page in new[] { 1, 96 })
            store.Change(deck, [new(page, null, new Mark(Mark.NewId(), "#111111", 2,
                [new(.2f, .3f)], $"Slide {page} note"))]);
    }
    return;
}
void Check(bool value, string message)
{
    if (!value)
        throw new Exception(message);
    Console.WriteLine("PASS " + message);
}
PenPreferenceChecks.Run(Check);
const string dataVariable = "INDICOINK_NATIVE_DATA";
var previousFolder = Environment.GetEnvironmentVariable(dataVariable);
try
{
    foreach (var value in new[] { null, "", @"D:\library", @"D:\my saved conferences" })
    {
        Environment.SetEnvironmentVariable(dataVariable, value);
        var expectedFolder = value ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IndicoInk.Native");
        if (Library.ResolveFolder() != expectedFolder)
            throw new Exception($"Unexpected library folder for '{value ?? "<unset>"}'.");
    }
}
finally
{
    Environment.SetEnvironmentVariable(dataVariable, previousFolder);
}
Console.WriteLine("PASS library folder defaults and explicit overrides.");

foreach (var dates in new[] { "June 12, 2026 - June 14, 2026", "June 12-14, 2026", "June 12 – June 14, 2026", "2026-06-12 – 2026-06-14" })
    Check(ExportName.Markdown("IndicoInk Summit", dates, "Opening / results: overview") ==
        "2026-06-12 - IndicoInk Summit - Opening results overview notes.md", "export name for " + dates);
Check(ExportName.Markdown("Local / Notes", "February 30, 2026") == "Local Notes notes.md", "undated event export");
var longName = ExportName.Markdown("Conference", "", string.Concat(Enumerable.Repeat("🌐", 160)));
Check(longName.Length <= 200 && longName.EndsWith("... notes.md") &&
    Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(longName)) == longName, "Unicode-safe export filename length");
var url = Links.Event("https://indico.example/event/271/timetable/?foo=bar")!;
await IndicoTokenChecks.Run(url, Check);
Check(url.AbsoluteUri == "https://indico.example/event/271", "canonical event identity");
var json = """
{"results":[{"id":"271","title":"Computing","timezone":"Europe/Zurich","sessions":[{"title":"Morning","room":"Hall A","contributions":[{"id":"1","title":"Tracking","startDate":{"date":"2026-07-08","time":"10:30:00"},"folders":[{"attachments":[{"title":"Slides","url":"/files/main.pdf"}]}],"subContributions":[{"_type":"SubContribution","id":"1","db_id":73,"title":"Discussion"}]}]}]}]}
""";
var ev = Indico.Parse(url, json);
var talk = ev.Talks[0];
Check(
    ev.Talks.Count == 2
        && ev.Talks[1].Day == talk.Day
        && ev.Talks[1].Id == "sub/73"
        && talk.Room == "Hall A",
    "nested conference and inherited schedule"
);
Check(talk.Materials.Single().IsSlide, "relative PDF attachment");
await LinkedAgendaChecks.Run(ev, talk, Check);
IndicoDestinationChecks.Run(Check);
NestedTalkChecks.Run(url, Check);
DefaultDeckChecks.Run(ev, talk, Check);
AgendaQueryChecks.Run(Check);
AgendaClockChecks.Run(Check);
var dir = Directory.CreateTempSubdirectory("IndicoInk-check").FullName;
var book = new Book(ev.Url, talk.Id, talk.Materials[0].Url);
var mark = new Mark("s", "#111111", 2, [new(.2f, .4f)]);
if (args is ["--sync-app", var appPath])
{
    await SyncChecks.RunApp(Path.GetFullPath(appPath), ev, book, Check);
    return;
}
RecentConferenceChecks.Run(ev, Check);
await SyncChecks.Run(ev, book, Check);
await OfflineCoverageChecks.Run(ev, book, Check);
await ReaderWriteChecks.Run(ev, book, Check);
NotebookTagChecks.Run(ev, book, Check);
try
{
    using (var lib = new Library(dir))
    {
        lib.Save(ev);
        var id = lib.Open(book);
        lib.Bookmark(ev.Url, talk.Id, true);
        lib.Change(id, [new(1, null, mark)]);
        lib.SaveView(id, new(2, 1.75f, 15));
        lib.Save(ev with { Talks = [] });
    }
    using (var lib = new Library(dir))
    {
        var id = lib.Open(book);
        Check(
            lib.Get(ev.Url)!.Talks.All(t => t.Archived) && lib.Bookmarks(ev.Url).Contains(talk.Id),
            "refresh preserves removed bookmarked talks"
        );
        Check(
            lib.Counts(ev.Url)[talk.Id] == 1 && lib.View(id).Page == 2,
            "annotation and viewport survive restart"
        );
        Check(lib.History(id, false) == 1 && lib.Marks(id, 1).Count == 0, "persistent undo");
        Check(lib.History(id, true) == 1 && lib.Marks(id, 1).Single().Id == "s", "persistent redo");
        lib.Delete(ev.Url);
        Check(lib.Annotated(ev.Url).Count == 0 && lib.Events().Count == 0, "cascading deletion");
    }
}
finally
{
    Directory.Delete(dir, true);
}
AgendaChangesChecks.Run(Check);
await AgendaUpdateChecks.Run(Check);
var handler = new RedirectHandler();
await RedirectedAgendaChecks.Run(Check);
var network = new Network(s => "indp_test", handler);
using var bytes = new MemoryStream();
await network.Read(new Uri(url, "file"), url, bytes, 100, default);
Check(handler.Count == 2 && handler.Clean, "redirect never forwards credentials to another host");
await PortChecks.Run(Check);
await IndicoFailureChecks.Run(Check);
await ParallelAgendaChecks.Run(Check);
Console.WriteLine("Core checks complete.");

sealed class RedirectHandler : HttpMessageHandler
{
    public int Count;
    public bool Clean;

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage req,
        CancellationToken ct
    )
    {
        Count++;
        if (Count == 1 && req.Headers.Authorization?.Parameter == "indp_test")
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new("https://cdn.example/slides?ak=echo");
            return Task.FromResult(response);
        }
        Clean = req.Headers.Authorization == null && !req.RequestUri!.Query.Contains("ak");
        return Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Encoding.ASCII.GetBytes("%PDF-")),
            }
        );
    }
}
