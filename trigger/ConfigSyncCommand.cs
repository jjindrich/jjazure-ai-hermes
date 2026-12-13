using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace JJai.EmailTrigger;

public static partial class ConfigSyncCommand
{
    public static int Run(string configPath, string mcpConfigPath, string workspacePath)
    {
        var platformJson = "{}";
        if (mcpConfigPath == "-")
        {
            platformJson = Console.In.ReadToEnd();
            if (string.IsNullOrWhiteSpace(platformJson))
                platformJson = "{}";
        }
        else if (File.Exists(mcpConfigPath))
        {
            platformJson = File.ReadAllText(mcpConfigPath, Encoding.UTF8);
        }

        var managed = ParseManagedConnectors(platformJson);
        SyncYamlConfig(configPath, managed, workspacePath);

        var names = managed.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        Console.WriteLine("MCP connectors: " + (names.Count > 0 ? string.Join(", ", names) : "none"));
        return 0;
    }

    internal static Dictionary<string, string> ParseManagedConnectors(string json)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json))
            return result;

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("mcpServers", out var servers) ||
            servers.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var prop in servers.EnumerateObject())
        {
            if (string.Equals(prop.Name, "adc", StringComparison.Ordinal))
                continue;
            if (prop.Value.ValueKind != JsonValueKind.Object)
                continue;

            var type = prop.Value.TryGetProperty("type", out var tEl) && tEl.ValueKind == JsonValueKind.String
                ? tEl.GetString()
                : null;
            var url = prop.Value.TryGetProperty("url", out var uEl) && uEl.ValueKind == JsonValueKind.String
                ? uEl.GetString()
                : null;

            if (string.Equals(type, "http", StringComparison.Ordinal) && !string.IsNullOrEmpty(url))
            {
                var safeName = NonWordChars().Replace(prop.Name, "_");
                result[safeName] = url;
            }
        }

        return result;
    }

    internal static bool SyncYamlConfig(string configPath, Dictionary<string, string> managed, string workspacePath)
    {
        var stream = new YamlStream();
        if (File.Exists(configPath))
        {
            var raw = File.ReadAllText(configPath, Encoding.UTF8);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                using var reader = new StringReader(raw);
                stream.Load(reader);
            }
        }

        YamlMappingNode root;
        if (stream.Documents.Count > 0 && stream.Documents[0].RootNode is YamlMappingNode existingRoot)
        {
            root = existingRoot;
        }
        else
        {
            root = new YamlMappingNode();
            stream.Documents.Clear();
            stream.Documents.Add(new YamlDocument(root));
        }

        var before = SerializeYaml(stream);

        // Update mcp_servers: drop removed connector gateway entries and legacy jjai_pdf, upsert managed connectors.
        var hadServers = TryGetMapping(root, "mcp_servers", out var servers);
        servers ??= new YamlMappingNode();

        var toRemove = new List<YamlNode>();
        foreach (var entry in servers.Children)
        {
            var name = (entry.Key as YamlScalarNode)?.Value ?? string.Empty;
            if (managed.ContainsKey(name))
                continue;

            var url = entry.Value is YamlMappingNode sm &&
                      TryGetScalar(sm, "url", out var uVal)
                ? uVal ?? string.Empty
                : string.Empty;

            if (url.Contains("/api/connectorGateways/", StringComparison.Ordinal) ||
                string.Equals(name, "jjai_pdf", StringComparison.Ordinal))
            {
                toRemove.Add(entry.Key);
            }
        }

        foreach (var key in toRemove)
            servers.Children.Remove(key);

        foreach (var (name, url) in managed.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var toolsNode = new YamlMappingNode
            {
                { "resources", new YamlScalarNode("false") },
                { "prompts", new YamlScalarNode("false") },
            };
            var serverNode = new YamlMappingNode
            {
                { "url", new YamlScalarNode(url) },
                { "timeout", new YamlScalarNode("120") },
                { "connect_timeout", new YamlScalarNode("60") },
                { "tools", toolsNode },
            };
            SetChild(servers, name, serverNode);
        }

        if (servers.Children.Count > 0 || hadServers)
            SetChild(root, "mcp_servers", servers);

        // Enforce settings JJai depends on across reboots:
        // keep built-in terminal and file toolsets enabled (for built-in pdf / microsoft-office skills),
        // keep connections disabled, and remove legacy jjai-workspace plugin entries.
        var agent = EnsureMapping(root, "agent");
        var disabledToolsets = ReadStringList(agent, "disabled_toolsets")
            .Where(t => !string.Equals(t, "terminal", StringComparison.Ordinal) &&
                        !string.Equals(t, "file", StringComparison.Ordinal))
            .ToList();
        if (!disabledToolsets.Contains("connections", StringComparer.Ordinal))
            disabledToolsets.Add("connections");
        SetStringList(agent, "disabled_toolsets", disabledToolsets);

        var terminal = EnsureMapping(root, "terminal");
        SetChild(terminal, "cwd", new YamlScalarNode(workspacePath));

        var plugins = EnsureMapping(root, "plugins");
        var enabledPlugins = ReadStringList(plugins, "enabled")
            .Where(n => !string.Equals(n, "jjai-workspace", StringComparison.Ordinal))
            .ToList();
        SetStringList(plugins, "enabled", enabledPlugins);

        var disabledPlugins = ReadStringList(plugins, "disabled")
            .Where(n => !string.Equals(n, "jjai-workspace", StringComparison.Ordinal))
            .ToList();
        SetStringList(plugins, "disabled", disabledPlugins);

        if (TryGetMapping(plugins, "entries", out var entries) && entries is not null)
            RemoveChild(entries, "jjai-workspace");

        var after = SerializeYaml(stream);
        if (string.Equals(before, after, StringComparison.Ordinal))
            return false;

        var tmpPath = configPath + ".tmp";
        File.WriteAllText(tmpPath, after, new UTF8Encoding(false));
        File.Move(tmpPath, configPath, overwrite: true);
        return true;
    }

    private static string SerializeYaml(YamlStream stream)
    {
        using var sw = new StringWriter();
        stream.Save(sw, assignAnchors: false);
        // YamlStream.Save appends a trailing "...\n" document end marker; strip it for clean Hermes YAML.
        var text = sw.ToString();
        if (text.EndsWith("...\r\n", StringComparison.Ordinal))
            text = text[..^5];
        else if (text.EndsWith("...\n", StringComparison.Ordinal))
            text = text[..^4];
        return text;
    }

    private static bool TryGetMapping(YamlMappingNode parent, string key, out YamlMappingNode? map)
    {
        foreach (var kv in parent.Children)
        {
            if (kv.Key is YamlScalarNode s && string.Equals(s.Value, key, StringComparison.Ordinal))
            {
                map = kv.Value as YamlMappingNode;
                return true;
            }
        }
        map = null;
        return false;
    }

    private static bool TryGetScalar(YamlMappingNode parent, string key, out string? value)
    {
        foreach (var kv in parent.Children)
        {
            if (kv.Key is YamlScalarNode s && string.Equals(s.Value, key, StringComparison.Ordinal) &&
                kv.Value is YamlScalarNode val)
            {
                value = val.Value;
                return true;
            }
        }
        value = null;
        return false;
    }

    private static YamlMappingNode EnsureMapping(YamlMappingNode parent, string key)
    {
        if (TryGetMapping(parent, key, out var existing) && existing is not null)
            return existing;
        var created = new YamlMappingNode();
        SetChild(parent, key, created);
        return created;
    }

    private static void SetChild(YamlMappingNode parent, string key, YamlNode value)
    {
        YamlNode? existingKey = null;
        foreach (var kv in parent.Children)
        {
            if (kv.Key is YamlScalarNode s && string.Equals(s.Value, key, StringComparison.Ordinal))
            {
                existingKey = kv.Key;
                break;
            }
        }

        if (existingKey is not null)
            parent.Children[existingKey] = value;
        else
            parent.Add(key, value);
    }

    private static void RemoveChild(YamlMappingNode parent, string key)
    {
        YamlNode? existingKey = null;
        foreach (var kv in parent.Children)
        {
            if (kv.Key is YamlScalarNode s && string.Equals(s.Value, key, StringComparison.Ordinal))
            {
                existingKey = kv.Key;
                break;
            }
        }
        if (existingKey is not null)
            parent.Children.Remove(existingKey);
    }

    private static List<string> ReadStringList(YamlMappingNode parent, string key)
    {
        YamlNode? node = null;
        foreach (var kv in parent.Children)
        {
            if (kv.Key is YamlScalarNode s && string.Equals(s.Value, key, StringComparison.Ordinal))
            {
                node = kv.Value;
                break;
            }
        }

        if (node is YamlSequenceNode seq)
        {
            return seq.Children
                .OfType<YamlScalarNode>()
                .Select(s => (s.Value ?? string.Empty).Trim())
                .Where(s => s.Length > 0)
                .ToList();
        }

        if (node is YamlScalarNode scalar && !string.IsNullOrWhiteSpace(scalar.Value))
        {
            var raw = scalar.Value.Trim();
            try
            {
                var parsed = JsonSerializer.Deserialize<List<string>>(raw.Replace('\'', '"'));
                if (parsed is not null)
                    return parsed.Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            }
            catch (JsonException)
            {
                // Fall back to simple bracket-stripped CSV.
            }

            return raw.Trim('[', ']')
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(s => s.Length > 0)
                .ToList();
        }

        return [];
    }

    private static void SetStringList(YamlMappingNode parent, string key, IEnumerable<string> items)
    {
        var seq = new YamlSequenceNode();
        foreach (var item in items)
            seq.Add(new YamlScalarNode(item));
        SetChild(parent, key, seq);
    }

    [GeneratedRegex(@"\W")]
    private static partial Regex NonWordChars();
}
