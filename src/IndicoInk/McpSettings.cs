using System.Diagnostics;
using Microsoft.UI.Xaml;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private FrameworkElement McpSettings() => Surface(Column(
        Label("MCP server", 20),
        Label("Allow a local agent to list conferences, add events using your saved credentials and export notes and slides. The agent can use the server while IndicoInk is closed."),
        Label("Install the client’s command-line tool first. Registration applies to your Windows account."),
        Tools(Btn("Install MCP server for Codex", () => Run(ct => RegisterMcp("codex", ct))),
              Btn("Install MCP server for Claude Code", () => Run(ct => RegisterMcp("claude", ct))))), 12);

    private async Task RegisterMcp(string client, CancellationToken ct)
    {
        var server = Path.Combine(AppContext.BaseDirectory, "Mcp", "IndicoInk.Mcp.exe");
        if (!File.Exists(server))
            throw new FileNotFoundException("Install the complete IndicoInk package including the Mcp folder.");
        // The installed app directory changes with each MSIX update.
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "AppxManifest.xml")))
        {
            server = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "IndicoInk.Mcp.exe");
            if (!File.Exists(server))
                throw new FileNotFoundException("Enable IndicoInk.Mcp.exe in Windows Settings under App execution aliases.");
        }
        var executable = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(entry => entry.Trim().Trim('"'))
            .Where(Path.IsPathFullyQualified)
            .Select(entry => Path.Combine(entry, client + ".exe"))
            .FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException($"Install {client}.exe on PATH and restart IndicoInk.");
        var name = client == "codex" ? "Codex" : "Claude Code";
        if (!await Dialog($"Install MCP server for {name}?",
                $"Register “indicoink” with {name} for all projects? Only grant access to agents you trust.\n\n{server}",
                "Install"))
            return;
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            RedirectStandardOutput = true, RedirectStandardInput = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        string[] args = client == "codex"
            ? ["mcp", "add", "indicoink", "--", server]
            : ["mcp", "add", "--scope", "user", "--transport", "stdio", "indicoink", "--", server];
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException($"Could not start {name}.");
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        try { await process.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            throw;
        }
        await Task.WhenAll(error, output);
        if (process.ExitCode != 0)
            throw new IOException($"{name} registration failed. {(await error).Trim()} {(await output).Trim()}");
        Report($"MCP server registered. Restart {name} to use IndicoInk.");
    }
}
