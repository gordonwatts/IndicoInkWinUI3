using System.Net;
using System.Text;
using IndicoInk.Core;

internal static class PortChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        var handler = new ExtractionHandler();
        var source = new Uri("https://workshop.example/schedule");
        var prefs = new Preferences { Endpoint = "https://extract.example:8443/v1" };
        foreach (var previous in new Conference?[] { null, new(source.AbsoluteUri, "Event", "", "", [], true) })
        {
            string? prompt = null;
            try
            {
                await WebAgenda.ConfirmImport(source, prefs, "test-only", new Network(_ => null, handler),
                    previous, message => { prompt = message; return Task.FromResult(false); }, default, handler);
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
            _ => Task.FromResult(true),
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

    private sealed class ExtractionHandler : HttpMessageHandler
    {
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
