using IndicoInk.Core;
using System.Net;
using System.Text;

if(args is ["--seed",var folder,var pdf])
{
    using var store=new Library(folder);
    var fixture=new Material("Conference slides","https://indico.example/files/slides.pdf","application/pdf");
    var session=new Talk("1","Tracking workshop","A. Speaker","Computing","Hall A","2026-11-24 10:00","2026-11-24 11:00","https://indico.example/event/1/contributions/1/",[fixture]);
    var meeting=new Conference("https://indico.example/event/1","Native test conference","November 24, 2026","America/Los_Angeles",[session]);
    store.Save(meeting);
    var target=store.CachePath(new(meeting.Url,session.Id,fixture.Url));
    Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(pdf,target,true);
    return;
}
void Check(bool value,string message) { if(!value) throw new Exception(message); Console.WriteLine("PASS "+message); }
var url=Links.Event("https://indico.example/event/271/timetable/?foo=bar")!;
Check(url.AbsoluteUri=="https://indico.example/event/271","canonical event identity");
var json="""
{"results":[{"id":"271","title":"Computing","timezone":"Europe/Zurich","sessions":[{"title":"Morning","room":"Hall A","contributions":[{"id":"1","title":"Tracking","startDate":{"date":"2026-07-08","time":"10:30:00"},"folders":[{"attachments":[{"title":"Slides","url":"/files/main.pdf"}]}],"subContributions":[{"_type":"SubContribution","id":"1","db_id":73,"title":"Discussion"}]}]}]}]}
""";
var ev=Indico.Parse(url,json);
var talk=ev.Talks[0];
Check(ev.Talks.Count==2 && ev.Talks[1].Day==talk.Day && ev.Talks[1].Id=="73" && talk.Room=="Hall A","nested conference and inherited schedule");
Check(talk.Materials.Single().IsSlide,"relative PDF attachment");
var dir=Directory.CreateTempSubdirectory("IndicoInk-check").FullName;
var book=new Book(ev.Url,talk.Id,talk.Materials[0].Url);
var mark=new Mark("s","#111111",2,[new(.2f,.4f)]);
try
{
    using(var lib=new Library(dir))
    {
        lib.Save(ev);
        var id=lib.Open(book);
        lib.Bookmark(ev.Url,talk.Id,true);
        lib.Change(id,[new(1,null,mark)]);
        lib.SaveView(id,new(2,1.75f,15));
        lib.Save(ev with {Talks=[]});
    }
    using(var lib=new Library(dir))
    {
        var id=lib.Open(book);
        Check(lib.Get(ev.Url)!.Talks.All(t=>t.Archived) && lib.Bookmarks(ev.Url).Contains(talk.Id),"refresh preserves removed bookmarked talks");
        Check(lib.Counts(ev.Url)[talk.Id]==1 && lib.View(id).Page==2,"annotation and viewport survive restart");
        Check(lib.History(id,false)==1 && lib.Marks(id,1).Count==0,"persistent undo");
        Check(lib.History(id,true)==1 && lib.Marks(id,1).Single().Id=="s","persistent redo");
        lib.Delete(ev.Url);
        Check(lib.Annotated(ev.Url).Count==0 && lib.Events().Count==0,"cascading deletion");
    }
}
finally {Directory.Delete(dir,true);}
var handler=new RedirectHandler();
var network=new Network(s=>"indp_test",handler);
using var bytes=new MemoryStream();
await network.Read(new Uri(url,"file"),url,bytes,100,default);
Check(handler.Count==2 && handler.Clean,"redirect never forwards credentials to another host");
await PortChecks.Run(Check);
Console.WriteLine("Core checks complete.");

sealed class RedirectHandler : HttpMessageHandler
{
    public int Count;
    public bool Clean;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
    {
        Count++;
        if(Count==1 && req.Headers.Authorization?.Parameter=="indp_test")
        {
            var response=new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location=new("https://cdn.example/slides?ak=echo");
            return Task.FromResult(response);
        }
        Clean=req.Headers.Authorization==null && !req.RequestUri!.Query.Contains("ak");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(Encoding.ASCII.GetBytes("%PDF-"))});
    }
}


