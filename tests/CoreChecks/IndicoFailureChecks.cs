using System.Net;
using IndicoInk.Core;

internal sealed class IndicoFailureChecks : HttpMessageHandler
{
    private static readonly Uri Source = new("https://workshop.example/event/42");
    private const string Valid = """{"results":[{"id":"42","title":"Conference"}]}""";
    private readonly Queue<HttpResponseMessage> replies = new();
    private int requests;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        requests++;
        if (request.RequestUri!.AbsolutePath != "/export/event/42.json")
            throw new Exception("Unexpected webpage or AI request.");
        return Task.FromResult(replies.Dequeue());
    }

    public static async Task Run(Action<bool, string> check)
    {
        foreach (var (code, content, expected) in new[]
        {
            (400, "", "HTTP 400"),
            (404, "", "HTTP 404"),
            (405, "", "HTTP 405"),
            (200, "{", "JSON"),
            (200, """{"results":[{"title":"Other","id":"9"}]}""", "requested Indico event"),
        })
        {
            foreach (var choice in Enum.GetValues<IndicoFailureChoice>())
            {
                using var handler = new IndicoFailureChecks();
                handler.replies.Enqueue(new((HttpStatusCode)code) { Content = new StringContent(content) });
                handler.replies.Enqueue(new(HttpStatusCode.OK) { Content = new StringContent(Valid) });
                var net = new Network(_ => null, handler);
                var steps = new List<string>();
                var trusted = new Preferences { TrustedAgendaServices = ["https://api.openai.com/v1/responses"] };
                Task<Conference> Extract()
                {
                    steps.Add("extract");
                    // A missing key after choosing AI requires setup even for a trusted endpoint.
                    bool missingKey = code == 400;
                    return WebAgenda.ConfirmImport(Source, missingKey ? trusted : new(),
                        missingKey ? null : "fake", net, null,
                        _ => { steps.Add("confirm"); return Task.FromResult(AgendaConsent.Cancel); },
                        _ => throw new Exception("Unexpected remembered preference."), default, handler,
                        new AgendaSetup(
                            _ => { steps.Add("setup"); return Task.FromResult(false); },
                            () => throw new Exception("Unexpected configuration.")));
                }

                Conference? result = null;
                try
                {
                    result = await IndicoImport.Load(() => net.Event(Source, default), reason =>
                    {
                        check(reason.Contains(expected), "Explain " + expected);
                        steps.Add("choose");
                        return Task.FromResult(choice);
                    }, Extract, default);
                }
                catch (OperationCanceledException) when (choice != IndicoFailureChoice.Retry) { }
                var retry = choice == IndicoFailureChoice.Retry;
                check(handler.requests == (retry ? 2 : 1)
                    && (retry ? result?.Title == "Conference" : result == null)
                    && steps.SequenceEqual(choice == IndicoFailureChoice.TryAI
                        ? ["choose", "extract", code == 400 ? "setup" : "confirm"] : ["choose"]),
                    $"{choice} on {expected} respects separate setup and consent");
            }
        }

        // Remembering a service may skip its send prompt, never the fallback decision.
        foreach (var choice in Enum.GetValues<IndicoFailureChoice>())
        {
            using var handler = new IndicoFailureChecks();
            handler.replies.Enqueue(new(HttpStatusCode.NotFound));
            handler.replies.Enqueue(new(HttpStatusCode.NotFound));
            handler.replies.Enqueue(new(HttpStatusCode.OK) { Content = new StringContent(Valid) });
            var net = new Network(_ => null, handler);
            var prefs = new Preferences { TrustedAgendaServices = ["https://api.openai.com/v1/responses"] };
            var calls = 0;
            var chosen = 0;
            var extraction = new PortChecks.ExtractionHandler();
            try
            {
                var result = await IndicoImport.Load(() => net.Event(Source, default),
                    _ => Task.FromResult(++chosen == 1 ? IndicoFailureChoice.Retry : choice),
                    () =>
                    {
                        calls++;
                        return WebAgenda.ConfirmImport(Source, prefs, "test-only", new Network(_ => null, extraction),
                            null, _ => throw new Exception("Unexpected confirmation."),
                            _ => throw new Exception("Unexpected saved choice."), default, extraction);
                    }, default);
                check(choice != IndicoFailureChoice.Cancel && result.Web == (choice == IndicoFailureChoice.TryAI),
                    "Only an explicit fallback returns an AI agenda");
            }
            catch (OperationCanceledException) when (choice == IndicoFailureChoice.Cancel) { }
            var useAI = choice == IndicoFailureChoice.TryAI;
            check(chosen == 2 && calls == (useAI ? 1 : 0) && extraction.Requests == (useAI ? 2 : 0),
                $"Trusted service still requires explicit fallback on every failure ({choice})");
        }

        foreach (var code in new[] { 401, 403, 503, 429 })
        {
            using var handler = new IndicoFailureChecks();
            var response = new HttpResponseMessage((HttpStatusCode)code);
            if (code == 429)
                response.Headers.Add("cf-mitigated", "challenge");
            handler.replies.Enqueue(response);
            var net = new Network(_ => null, handler);
            try
            {
                await IndicoImport.Load(() => net.Event(Source, default),
                    _ => throw new Exception("Unexpected fallback choice."),
                    () => throw new Exception("Unexpected extraction."), default);
                throw new Exception("Unexpected success.");
            }
            catch (KeyRequiredException) when (code is 401 or 403) { }
            catch (BrowserVerificationException) when (code == 429) { }
            catch (HttpRequestException) when (code == 503) { }
            check(handler.requests == 1, $"HTTP {code} stays on its original error path");
        }
    }
}
