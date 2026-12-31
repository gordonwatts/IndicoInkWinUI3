namespace IndicoInk;

internal static class DiagnosticLog
{
    internal const string FileName = "indicoink.log";

    internal static void Record(string folder, bool enabled, Exception error)
    {
        if (enabled)
            File.AppendAllText(Path.Combine(folder, FileName), $"{DateTimeOffset.Now:u} {error.GetType().Name}\n");
    }
}
