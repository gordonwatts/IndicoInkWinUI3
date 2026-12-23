using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private static string McpCommand()
    {
        // The installed app directory changes with each MSIX update.
        return File.Exists(Path.Combine(AppContext.BaseDirectory, "AppxManifest.xml"))
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "IndicoInk.Mcp.exe")
            : Path.Combine(AppContext.BaseDirectory, "Mcp", "IndicoInk.Mcp.exe");
    }

    private Button McpCommandInfo()
    {
        var command = McpCommand();
        var path = Label(command);
        path.IsTextSelectionEnabled = true;
        path.TextWrapping = TextWrapping.Wrap;
        const string options = "Transport: stdio · No arguments";
        var details = Column(Label("Server command", 16), path, Caption(options),
            Btn("Copy executable path", () => Copy(command)));
        details.MaxWidth = 360;
        var info = Named(new Button
        {
            Content = new FontIcon { Glyph = "\uE946", FontSize = 16 },
            Style = UiStyle("SubtleButtonStyle"),
            Flyout = new Flyout { Content = details },
        }, "MCP startup command");
        ToolTipService.SetToolTip(info, $"Server command\n{command}\n{options}");
        return info;
    }

    private FrameworkElement McpSettings() => Surface(Column(
        Row(Label("MCP server", 20), McpCommandInfo()),
        Label("Allow a local agent to list conferences, add events using your saved credentials and export notes and slides. The agent can use the server while IndicoInk is closed."),
        Label("Install the client’s command-line tool first. Registration applies to your Windows account."),
        Tools(Btn("Install MCP server for Codex", () => Run(ct => RegisterMcp("codex", ct))),
              Btn("Install MCP server for Claude Code", () => Run(ct => RegisterMcp("claude", ct))))), 12);

    private async Task RegisterMcp(string client, CancellationToken ct)
    {
        var server = McpCommand();
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "Mcp", "IndicoInk.Mcp.exe")))
            throw new FileNotFoundException("Install the complete IndicoInk package including the Mcp folder.");
        if (!File.Exists(server))
            throw new FileNotFoundException("Enable IndicoInk.Mcp.exe in Windows Settings under App execution aliases.");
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
