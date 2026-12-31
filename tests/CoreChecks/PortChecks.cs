using System.Net;
using System.Text;
using IndicoInk.Core;

internal static class PortChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        await ConsentChecks(check);
        await SetupChecks(check);
        var handler = new ExtractionHandler();
        var source = new Uri("https://workshop.example/schedule");
        var prefs = new Preferences { Endpoint = "https://extract.example:8443/v1" };
        foreach (var previous in new Conference?[] { null, new(source.AbsoluteUri, "Event", "", "", [], true) })
        {
            string? prompt = null;
            try
            {
                await WebAgenda.ConfirmImport(source, prefs, "test-only", new Network(_ => null, handler),
                    previous, message => { prompt = message; return Task.FromResult(AgendaConsent.Cancel); },
                    _ => throw new Exception("Remembered a cancellation."), default, handler);
                throw new Exception("Cancelled import completed.");
            }
            catch (OperationCanceledException) { }
            check(handler.Requests == 0 && prompt != null
                && prompt.Contains("https://extract.example:8443") && prompt.Contains("workshop.example")
                && prompt.Contains("full source URL") && prompt.Contains("page text") && prompt.Contains("links")
                && prompt.Contains("talk IDs, titles and start times") == (previous != null)
                && !prompt.Contains("test-only"), $"cancelled {(previous == null ? "import" : "refresh")} discloses fields and sends nothing");
        }
        var result = await WebAgenda.ConfirmImport(
            new("https://workshop.example/schedule"),
            new(),
            "test-only",
            new Network(_ => null, handler),
            null,
            _ => Task.FromResult(AgendaConsent.Send),
            _ => throw new Exception("Remembered a one-time approval."),
            default,
            handler
        );
        check(
            result.Web
                && result.Talks.Single().Materials.Count == 1
                && result.Talks.Single().Materials[0].IsSlide
                && handler.UsedToken,
            "web extraction uses the configured endpoint and accepts only source links"
        );
    }

    private static async Task SetupChecks(Action<bool, string> check)
    {
        var prefs = new Preferences { TrustedAgendaServices = ["https://api.openai.com/v1/responses"] };
        var saved = new Conference("https://event.example/schedule", "Original", "", "", [], true);
        foreach (var (route, source, previous) in new (string, Uri, Conference?)[]
        {
            ("direct", new("https://event.example/program?day=2"), null),
            ("linked", new("https://linked.example/track?room=12"), null),
            ("refresh", new(saved.Url), saved),
        })
        {
            for (int stop = 1; stop <= 3; stop++)
            {
                var handler = new ExtractionHandler();
                var steps = new List<string>();
                var setup = new AgendaSetup(message =>
                {
                    check(message.Contains(source.AbsoluteUri) && message.Contains("charge")
                        && message.Contains("page text and links")
                        && message.Contains("talk IDs") == (previous != null), $"{route} setup disclosure");
                    steps.Add("offer");
                    return Task.FromResult(stop != 1);
                }, () =>
                {
                    steps.Add("configure");
                    return Task.FromResult<(Preferences, string)?>(stop == 2 ? null : (prefs, "test-only"));
                });
                try
                {
                    await WebAgenda.ConfirmImport(source, prefs, null, new Network(_ => null, handler), previous,
                        message =>
                        {
                            check(message.Contains(source.AbsoluteUri) && !message.Contains("test-only"),
                                $"{route} confirmation retains address without exposing key");
                            steps.Add("confirm");
                            return Task.FromResult(AgendaConsent.Cancel);
                        }, _ => throw new Exception("Cancellation remembered."), default, handler, setup);
                    throw new Exception("Canceled setup completed.");
                }
                catch (OperationCanceledException) { }
                check(steps.SequenceEqual(new[] { "offer", "configure", "confirm" }.Take(stop))
                    && handler.Requests == 0 && saved.Title == "Original",
                    $"{route} setup cancellation at step {stop} leaves agenda intact and sends nothing");
            }
        }
    }

    private static async Task ConsentChecks(Action<bool, string> check)
    {
        var handler = new ExtractionHandler();
        var prefs = new Preferences();
        var source = new Uri("https://workshop.example/schedule?room=12&day=2");
        var prompts = new List<string>();
        var choice = AgendaConsent.Cancel;
        Task<Conference> Request(string? key = "test-only", Conference? previous = null) =>
            WebAgenda.ConfirmImport(source, prefs, key, new Network(_ => null, handler), previous,
                message => { prompts.Add(message); return Task.FromResult(choice); },
                service => prefs = prefs with { TrustedAgendaServices = [.. prefs.TrustedAgendaServices, service] },
                default, handler);

        bool Disclosed(string message) =>
            message.Contains("OpenAI") && message.Contains(prefs.Endpoint + "/responses")
            && message.Contains(prefs.Model) && message.Contains(source.AbsoluteUri)
            && message.Contains("charge") && message.Contains("errors")
            && message.Contains("ink and typed notes") && !message.Contains("test-only");
        try
        {
            await Request(null);
            throw new Exception("Missing key accepted.");
        }
        catch (InvalidOperationException e)
        {
            check(Disclosed(e.Message) && prompts.Count == 0 && handler.Requests == 0,
                "missing-key explanation discloses transfer without requesting consent or fetching");
        }
        try { await Request(); throw new Exception("Declined request completed."); }
        catch (OperationCanceledException) { }
        check(Disclosed(prompts.Single()) && prefs.TrustedAgendaServices.Length == 0 && handler.Requests == 0,
            "providing the initial key does not grant consent");

        choice = AgendaConsent.Send;
        handler.FailOnce = true;
        try { await Request(); throw new Exception("Expected model error."); }
        catch (InvalidOperationException e) when (e.Message.Contains("HTTP 503")) { }
        choice = AgendaConsent.Always;
        var prior = await Request();
        check(prompts.Count == 3 && handler.Requests == 4, "a retry needs new consent after one-time approval");
        var original = prefs.Endpoint;
        prefs = System.Text.Json.JsonSerializer.Deserialize<Preferences>(
            System.Text.Json.JsonSerializer.Serialize(prefs))!;
        choice = AgendaConsent.Cancel;
        await Request(previous: prior);
        source = new("https://other.example/meeting");
        await Request();
        check(prompts.Count == 3 && handler.Requests == 8,
            "remembered consent survives reload and covers refresh and other sites");
        foreach (var endpoint in new[] { "https://api.openai.com/other", "https://api.openai.com:8443/v1", "https://elsewhere.example/v1" })
        {
            prefs = prefs with { Endpoint = endpoint };
            try { await Request(); throw new Exception("Trusted a different service."); }
            catch (OperationCanceledException) { }
            check(prompts.Last().Contains(endpoint) && handler.Requests == 8, "a new service asks before fetching");
        }
        prefs = prefs with { Endpoint = original, TrustedAgendaServices = [] };
        try { await Request(previous: prior); throw new Exception("Reset failed."); }
        catch (OperationCanceledException) { }
        check(prompts.Count == 7 && handler.Requests == 8, "reset restores refresh consent");
        choice = AgendaConsent.Always;
        await Request(previous: prior);
        choice = AgendaConsent.Cancel;
        await Request();
        check(prompts.Count == 8 && handler.Requests == 12, "consent remembered on refresh covers opening");
    }

    internal sealed class ExtractionHandler : HttpMessageHandler
    {
        internal bool FailOnce;
        internal bool UsedToken;
        internal int Requests;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage req,
            CancellationToken ct
        )
        {
            Requests++;
            var payload =
                "<html><body>Test schedule <a href='/meeting.pdf'>slides</a></body></html>";
            if (req.Method == HttpMethod.Post)
            {
                if (FailOnce)
                {
                    FailOnce = false;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                }
                UsedToken =
                    req.Headers.Authorization?.Parameter == "test-only"
                    && req.RequestUri!.AbsolutePath.EndsWith("/responses");
                var text =
                    """{"title":"Workshop","dates":"Tomorrow","talks":[{"title":"Physics","materials":[{"title":"PDF","url":"https://workshop.example/meeting.pdf"},{"title":"Invented","url":"https://elsewhere.example/unknown.pdf"}]}]}""";
                payload = System.Text.Json.JsonSerializer.Serialize(
                    new
                    {
                        output = new[]
                        {
                            new { content = new[] { new { type = "output_text", text } } },
                        },
                    }
                );
            }
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload, Encoding.UTF8),
                }
            );
        }
    }
}
