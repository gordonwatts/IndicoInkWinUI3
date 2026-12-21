using System.Net;
using System.Text.Json;
using IndicoInk.Core;

internal sealed class RedirectedAgendaChecks(string markup, string expected) : HttpMessageHandler
{
    private static readonly Uri Start = new("https://workshop.example/start");
    private string? sentPage;

    public static async Task Run(Action<bool, string> check)
    {
        foreach (var (markup, expected) in new[]
        {
            ("", "https://workshop.example/meetings/22/"),
            ("<base href='../files/'>", "https://workshop.example/meetings/files/"),
            ("<base href='https://cdn.example/docs/'>", "https://cdn.example/docs/"),
            ("<base href='file:///tmp/'>", "https://workshop.example/meetings/22/"),
            ("<base href='http://localhost/'>", "https://workshop.example/meetings/22/")
        })
        {
            var handler = new RedirectedAgendaChecks(markup, expected);
            var agenda = await WebAgenda.Import(Start, new(), "fake", new Network(_ => null, handler), null,
                default, handler);
            var talk = agenda.Talks.Single();
            check(agenda.Url == Start.AbsoluteUri && handler.sentPage!.Contains(expected + "slides.pdf")
                && talk.Url == expected + "talk" && talk.Materials.Single().Url == expected + "slides.pdf",
                $"redirect and {markup} resolve validated links while keeping the original conference URL");
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri == Start)
            return new(HttpStatusCode.Redirect) { Headers = { Location = new("/meetings/22/", UriKind.Relative) } };
        if (request.Method == HttpMethod.Get)
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent($"{markup}<body><a href='talk'>Talk</a><a href='slides.pdf'>Slides</a></body>")
            };

        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        using var input = JsonDocument.Parse(body.RootElement.GetProperty("input").GetString()!);
        sentPage = input.RootElement.GetProperty("page").GetString();
        var text = JsonSerializer.Serialize(new
        {
            title = "Workshop",
            talks = new[]
            {
                new
                {
                    title = "Talk", url = "talk",
                    materials = new[] { new { url = expected + "slides.pdf" }, new { url = "invented.pdf" } }
                }
            }
        });
        return new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                output = new[] { new { content = new[] { new { type = "output_text", text } } } }
            }))
        };
    }
}
