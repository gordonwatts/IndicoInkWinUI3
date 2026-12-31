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
        var button = new Button { Content = title, IsEnabled = false };
        var status = Caption("Checking configuration…");
        var remove = Named(new Button { Content = "Remove", Visibility = Visibility.Collapsed },
            $"Remove MCP server from {name}");
        var panel = Column(Tools(button, remove), status);
        panel.Spacing = 4;
        Task<McpRegistration> Read() => Task.Run(() => McpConfig.Read(client, McpConfig.UserFile(client)));

        void ShowState(McpRegistration state)
        {
            button.IsEnabled = state == McpRegistration.Missing;
            button.Content = state == McpRegistration.Installed ? $"{name} · Installed" : title;
            remove.Visibility = state == McpRegistration.Installed ? Visibility.Visible : Visibility.Collapsed;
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
            ShowState(await Read());
        };
        button.Click += (_, _) => Run(ct => Change(false, ct));
        remove.Click += (_, _) => Run(ct => Change(true, ct));
        return panel;

        async Task Change(bool removing, CancellationToken ct)
        {
            try
            {
                var server = removing ? null : McpServerPath();
                if (removing)
                {
                    if (!await Dialog($"Remove MCP server from {name}?",
                            $"Remove “indicoink” from {name} for all projects on your Windows account? " +
                            "This leaves other clients, the app and your notes unchanged.", "Remove"))
                        return;
                }
                else if (!await Dialog($"Connect {name} to IndicoInk?",
                        Column(
                            Label($"{name} will be able to list your conferences, read and export your notes and slides, and add conferences using your saved credentials."),
                            Label("This access applies to all projects under your Windows account, even when IndicoInk is closed. To revoke access, choose Remove in Settings → MCP server and restart the client."),
                            Caption($"Server command for “indicoink” (stdio)\n{server}")),
                        "Connect"))
                    return;

                // The user may have removed or replaced this entry while the prompt was open.
                var before = await Read();
                if (before != (removing ? McpRegistration.Installed : McpRegistration.Missing))
                {
                    ShowState(before);
                    return;
                }
                await RunMcpCli(client, name, server, ct);
                var after = await Read();
                ShowState(after);
                ct.ThrowIfCancellationRequested();
                if (removing && after == McpRegistration.Missing)
                    status.Text = $"Removed. Restart {name} to apply the change.";
                else if (!removing && after == McpRegistration.Installed)
                    await Dialog("MCP server added", $"IndicoInk was added to {name}. Restart {name} to use it.", "", "OK");
                else
                    status.Text = $"Couldn’t verify the change. {status.Text}";
            }
            catch (OperationCanceledException)
            {
                ShowState(await Read());
                throw;
            }
            catch (Exception ex)
            {
                ShowState(await Read());
                status.Text = ex.Message;
                throw;
            }
        }
    }

    private static string McpServerPath()
    {
        var server = McpCommand();
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "Mcp", "IndicoInk.Mcp.exe")))
            throw new FileNotFoundException("Install the complete IndicoInk package including the Mcp folder.");
        if (!File.Exists(server))
            throw new FileNotFoundException("Enable IndicoInk.Mcp.exe in Windows Settings under App execution aliases.");
        return server;
    }

    private static async Task RunMcpCli(string client, string name, string? server, CancellationToken ct)
    {
        var executable = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(entry => entry.Trim().Trim('"'))
            .Where(Path.IsPathFullyQualified)
            .Select(entry => Path.Combine(entry, client + ".exe"))
            .FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException($"Install {client}.exe on PATH and restart IndicoInk.");
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            RedirectStandardOutput = true, RedirectStandardInput = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        foreach (var arg in McpConfig.Arguments(client, server))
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
        {
            var operation = server == null ? "removal" : "registration";
            throw new IOException($"{name} {operation} failed (exit code {process.ExitCode}).");
        }
    }
}
