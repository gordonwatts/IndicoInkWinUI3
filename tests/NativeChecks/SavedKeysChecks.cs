internal static class SavedKeysChecks
{
    internal static void Run()
    {
        const string site = "https://example.org";
        const string ai = "responses/https://example.org";
        const string local = "responses/http://localhost:9000";
        var keys = new IndicoInk.SavedKeys([local, "https://z.example.org", ai, site, "test/other"]);
        if (!keys.Sites.SequenceEqual([site, "https://z.example.org"]) ||
            !keys.HasSite("https://EXAMPLE.org") || !keys.Services.SequenceEqual([local, ai]) ||
            keys.ForEndpoint(new Uri(site + "/v1")) != ai ||
            keys.ForEndpoint(new Uri("http://localhost:9000/v1")) != local ||
            keys.ForEndpoint(new Uri("http://localhost:9001")) != null)
            throw new Exception("Settings must distinguish Indico sites and AI credentials by service.");
        var removed = new IndicoInk.SavedKeys([site]);
        if (!removed.HasSite(site) || removed.ForEndpoint(new Uri(site)) != null ||
            new IndicoInk.SavedKeys([]).Sites.Length != 0)
            throw new Exception("Removing a service key must leave the Indico site intact.");
        Console.WriteLine("PASS separate saved Indico sites and AI endpoint keys.");
    }
}
