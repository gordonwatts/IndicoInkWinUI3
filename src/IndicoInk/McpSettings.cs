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
        Tools(McpClientSettings("codex", "Codex"), McpClientSettings("claude", "Claude Code"))), 12);

    private FrameworkElement McpClientSettings(string client, string name)
    {
        var title = $"Install MCP server for {name}";
        var button = new Microsoft.UI.Xaml.Controls.Button { Content = title, IsEnabled = false };
        var status = Caption("Checking configuration…");
        var panel = Column(button, status);
        panel.Spacing = 4;
        void ShowState(McpRegistration state)
        {
            button.IsEnabled = state == McpRegistration.Missing;
            button.Content = state == McpRegistration.Installed ? $"{name} · Installed" : title;
            status.Text = state switch
            {
                McpRegistration.Installed => "Registered for this Windows account.",
                McpRegistration.Conflict => "Another server uses the name indicoink.",
                McpRegistration.Unknown => $"Couldn’t read the {name} configuration.",
                _ => "Not installed",
            };
        }
        panel.Loaded += async (_, _) =>
        {
            button.IsEnabled = false;
            ShowState(await Task.Run(() => McpConfig.Read(client, McpConfig.UserFile(client))));
        };
        button.Click += (_, _) => Run(async ct =>
        {
            bool installed;
            try
            {
                installed = await RegisterMcp(client, name, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                status.Text = $"Couldn’t install for {name}.";
                throw;
            }
            if (!installed) return;
            ShowState(McpRegistration.Installed);
            await Dialog("MCP server added", $"IndicoInk was added to {name}. Restart {name} to use it.", "", "OK");
        });
        return panel;
    }

    private async Task<bool> RegisterMcp(string client, string name, CancellationToken ct)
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
        if (!await Dialog($"Install MCP server for {name}?",
                $"Register “indicoink” with {name} for all projects? Only grant access to agents you trust.\n\n{server}",
                "Install"))
            return false;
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
        return true;
    }
}
