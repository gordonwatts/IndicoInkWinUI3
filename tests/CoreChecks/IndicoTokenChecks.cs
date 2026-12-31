using System.Net;
using IndicoInk.Core;

internal sealed class IndicoTokenChecks : HttpMessageHandler
{
    private readonly List<string?> tokens = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var token = request.Headers.Authorization?.Parameter;
        tokens.Add(token);
        var uri = request.RequestUri!;
        if (uri.AbsolutePath == "/challenge")
        {
            var denied = new HttpResponseMessage(HttpStatusCode.Forbidden);
            denied.Headers.Add("cf-mitigated", "challenge");
            return Task.FromResult(denied);
        }
        if (uri.AbsolutePath == "/redirect" && token == "indp_new")
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect)
                { Headers = { Location = new Uri("https://indico.example:444/other.pdf") } });
        if (uri.AbsolutePath == "/other.pdf")
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        if (uri.AbsolutePath.StartsWith("/export/"))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(token == "indp_new"
                    ? """{"results":[{"id":"271","title":"Workshop"}]}"""
                    : """{"results":[]}""")
            });
        return Task.FromResult(new HttpResponseMessage(token == "indp_new"
            ? HttpStatusCode.OK : HttpStatusCode.Forbidden) { Content = new StringContent("file") });
    }

    internal static async Task Run(Uri url, Action<bool, string> check)
    {
        using var handler = new IndicoTokenChecks();
        string? saved = null;
        int writes = 0, prompts = 0;
        var network = new Network(_ => saved, handler);
        void Save(string origin, string key)
        {
            if (origin != "https://indico.example") throw new Exception("Wrong token origin");
            saved = key;
            writes++;
        }
        (string Token, bool Remember)? answer = ("indp_new", false);
        Task<(string, bool)?> Prompt(KeyRequiredException error, bool hadToken)
        {
            prompts++;
            if (hadToken != (saved != null) || error.Resource.Contains('?'))
                throw new Exception("Invalid access explanation");
            return Task.FromResult(answer);
        }
        Task<Uri> Download(string path = "/slides.pdf?private=1") =>
            network.Read(new(url, path), url, Stream.Null, 100, default);
        var ev = await network.WithToken(() => network.Event(url, default), Prompt, Save);
        check(ev.Title == "Workshop" && writes == 0 && prompts == 1, "one-time protected agenda");
        saved = "indp_prior";
        await network.WithToken(() => Download(), Prompt, Save);
        check(writes == 0 && saved == "indp_prior", "one-time attachment preserves prior token");
        answer = ("indp_bad", true);
        try { await network.WithToken(() => Download(), Prompt, Save); throw new Exception("Expected denial"); }
        catch (KeyRequiredException) { }
        answer = null;
        try { await network.WithToken(() => Download(), Prompt, Save); throw new Exception("Expected cancel"); }
        catch (OperationCanceledException) { }
        answer = ("indp_new", true);
        try
        {
            await network.WithToken(async () =>
            {
                var result = await Download();
                if (handler.tokens.Last() == "indp_new") throw new InvalidDataException("Invalid deck");
                return result;
            }, Prompt, Save);
            throw new Exception("Expected failed validation");
        }
        catch (InvalidDataException) { }
        check(saved == "indp_prior" && writes == 0, "failed, canceled and invalid downloads never replace a token");
        var before = prompts;
        try { await network.WithToken(() => Download("/challenge"), Prompt, Save); throw new Exception("Expected challenge"); }
        catch (BrowserVerificationException) { }
        check(prompts == before, "browser verification bypasses token prompts");
        await network.WithToken(() => Download("/redirect"), Prompt, Save);
        check(handler.tokens.Last() == null && writes == 0, "different port receives no trial token");
        await network.WithToken(() => network.Event(url, default), Prompt, Save);
        await Download();
        check(saved == "indp_new" && writes == 1 && handler.tokens.Last() == saved, "validated agenda token reused for download");
    }
}
