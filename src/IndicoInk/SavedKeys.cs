using IndicoInk.Core;

namespace IndicoInk;

// Only target names are needed to manage saved keys. Never read their values into Settings.
internal sealed class SavedKeys(IEnumerable<string> targets)
{
    private const string AiPrefix = "responses/";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal string[] Sites { get; } = targets.Where(t => Links.Https(t) != null).Order(Names).ToArray();
    internal string[] Services { get; } = targets
        .Where(t => t.StartsWith(AiPrefix, StringComparison.OrdinalIgnoreCase) && Links.Web(Service(t)) != null)
        .Order(Names).ToArray();

    internal bool HasSite(string site) => Sites.Contains(site, Names);
    internal static string Service(string target) => target[AiPrefix.Length..];

    internal string? ForEndpoint(Uri endpoint) =>
        Services.FirstOrDefault(t => Names.Equals(Service(t), endpoint.GetLeftPart(UriPartial.Authority)));
}
