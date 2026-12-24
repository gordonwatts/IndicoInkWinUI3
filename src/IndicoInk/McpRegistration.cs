using System.Text.Json;
using Tomlyn;
using Tomlyn.Model;

namespace IndicoInk;

internal enum McpRegistration { Missing, Installed, Conflict, Unknown }

internal static class McpConfig
{
    internal static string[] Arguments(string client, string? server) => (client, server) switch
    {
        ("codex", null) => ["mcp", "remove", "indicoink"],
        ("claude", null) => ["mcp", "remove", "--scope", "user", "indicoink"],
        ("codex", _) => ["mcp", "add", "indicoink", "--", server],
        ("claude", _) => ["mcp", "add", "--scope", "user", "--transport", "stdio", "indicoink", "--", server],
        _ => throw new ArgumentOutOfRangeException(nameof(client)),
    };

    // Only inspect the user scope we register in. In particular, 'claude mcp list'
    // can start other servers for health checks when someone opens Settings.
    internal static string UserFile(string client)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (client == "codex")
            return Path.Combine(Environment.GetEnvironmentVariable("CODEX_HOME") ?? Path.Combine(home, ".codex"), "config.toml");
        return Path.Combine(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") ?? home, ".claude.json");
    }

    internal static McpRegistration Read(string client, string path)
    {
        try
        {
            var text = File.ReadAllText(path);
            string? command;
            if (client == "codex")
            {
                var config = TomlSerializer.Deserialize<TomlTable>(text);
                if (config == null || !config.TryGetValue("mcp_servers", out var servers))
                    return McpRegistration.Missing;
                if (servers is not TomlTable table) return McpRegistration.Unknown;
                if (!table.TryGetValue("indicoink", out var entry)) return McpRegistration.Missing;
                if (entry is not TomlTable server) return McpRegistration.Unknown;
                server.TryGetValue("command", out var value);
                command = value as string;
            }
            else
            {
                using var config = JsonDocument.Parse(text);
                if (!config.RootElement.TryGetProperty("mcpServers", out var servers) ||
                    !servers.TryGetProperty("indicoink", out var server))
                    return McpRegistration.Missing;
                command = server.TryGetProperty("command", out var value) ? value.GetString() : null;
            }
            return string.Equals(Path.GetFileName(command), "IndicoInk.Mcp.exe", StringComparison.OrdinalIgnoreCase)
                ? McpRegistration.Installed : McpRegistration.Conflict;
        }
        catch (FileNotFoundException) { return McpRegistration.Missing; }
        catch (DirectoryNotFoundException) { return McpRegistration.Missing; }
        // Never display parser errors containing user configuration or credentials.
        catch (Exception) { return McpRegistration.Unknown; }
    }
}
