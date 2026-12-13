using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using YamlDotNet.RepresentationModel;

namespace JJai.EmailTrigger;

/// <summary>
/// Thin MCP JSON-RPC client for ACA Sandbox MCP connectors:
/// - <c>probe-mcp</c>: verifies connectors respond to MCP <c>initialize</c> via the egress proxy.
/// - <c>onedrive upload|download</c>: transfers binary files directly between <c>/opt/data/workspace</c>
///   and the personal OneDrive MCP connector without passing base64 through LLM context.
/// </summary>
public static class McpBridgeCommand
{
    private const int MaxFileBytes = 4 * 1024 * 1024;
    private const string McpProtocolVersion = "2025-06-18";

    public static async Task<int> ProbeMcpAsync(string mcpConfigPath, string[] names)
    {
        if (!File.Exists(mcpConfigPath))
        {
            Console.Error.WriteLine($"MCP config file not found: {mcpConfigPath}");
            return 1;
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(mcpConfigPath, Encoding.UTF8));
        if (!doc.RootElement.TryGetProperty("mcpServers", out var servers) ||
            servers.ValueKind != JsonValueKind.Object)
        {
            Console.Error.WriteLine("mcpServers missing in config.");
            return 1;
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        foreach (var name in names)
        {
            if (!servers.TryGetProperty(name, out var entry) ||
                !entry.TryGetProperty("url", out var urlEl) ||
                urlEl.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(urlEl.GetString()))
            {
                Console.Error.WriteLine($"Connector {name} not found in {mcpConfigPath}");
                return 1;
            }

            var url = urlEl.GetString()!;
            var result = await PostMcpAsync(http, url, "initialize", new
            {
                protocolVersion = McpProtocolVersion,
                capabilities = new { },
                clientInfo = new { name = "jjai-probe", version = "1.0" },
            });

            if (result is null ||
                !result.RootElement.TryGetProperty("result", out var res) ||
                !res.TryGetProperty("serverInfo", out var info) ||
                !info.TryGetProperty("name", out var serverName))
            {
                Console.Error.WriteLine($"Connector {name} did not return valid MCP serverInfo.");
                return 1;
            }

            Console.WriteLine($"MCP connector {name}: {serverName.GetString()}");
        }

        return 0;
    }

    public static async Task<int> RunOneDriveAsync(TriggerOptions options, string[] args)
    {
        if (args.Length < 3 || args[0] is not ("upload" or "download"))
        {
            Console.Error.WriteLine(
                "Usage:\n" +
                "  jjai-onedrive upload <workspace-file> <onedrive-path> [--overwrite]\n" +
                "  jjai-onedrive download <onedrive-path> <workspace-file>");
            return 2;
        }

        var configPath = Path.Combine(options.HermesHome, "config.yaml");
        var mcpUrl = ResolveOneDriveMcpUrl(configPath);
        if (string.IsNullOrWhiteSpace(mcpUrl))
        {
            Console.Error.WriteLine($"OneDrive MCP connector URL not found in {configPath}.");
            return 1;
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        return args[0] == "upload"
            ? await UploadAsync(http, mcpUrl, options.Workspace, args[1], args[2], args.Skip(3).Contains("--overwrite", StringComparer.Ordinal))
            : await DownloadAsync(http, mcpUrl, options.Workspace, args[1], args[2]);
    }

    internal static string? ResolveOneDriveMcpUrl(string configPath)
    {
        if (!File.Exists(configPath)) return null;
        var stream = new YamlStream();
        using var reader = new StringReader(File.ReadAllText(configPath, Encoding.UTF8));
        stream.Load(reader);
        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root)
            return null;

        if (!TryGetMap(root, "mcp_servers", out var servers) || servers is null)
            return null;

        // Prefer jjai_onedrive / jjai_pdf, otherwise first connector gateway entry.
        foreach (var preferred in new[] { "jjai_onedrive", "jjai_pdf" })
        {
            if (TryGetMap(servers, preferred, out var entry) && entry is not null &&
                TryGetScalar(entry, "url", out var url) && !string.IsNullOrWhiteSpace(url))
                return url;
        }

        foreach (var kv in servers.Children)
        {
            if (kv.Value is YamlMappingNode entry &&
                TryGetScalar(entry, "url", out var url) &&
                !string.IsNullOrWhiteSpace(url) &&
                url.Contains("/api/connectorGateways/", StringComparison.Ordinal))
                return url;
        }

        return null;
    }

    internal static string? ResolveWorkspaceFile(string workspace, string relativeOrLocalPath)
    {
        if (string.IsNullOrWhiteSpace(relativeOrLocalPath)) return null;
        var root = Path.GetFullPath(workspace);
        var candidate = Path.IsPathRooted(relativeOrLocalPath)
            ? Path.GetFullPath(relativeOrLocalPath)
            : Path.GetFullPath(Path.Combine(root, relativeOrLocalPath));
        var rootPrefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(rootPrefix, StringComparison.Ordinal))
            return null;
        return candidate;
    }

    private static async Task<int> UploadAsync(
        HttpClient http, string mcpUrl, string workspace, string localPath, string remotePath, bool overwrite)
    {
        var fullLocal = ResolveWorkspaceFile(workspace, localPath);
        if (fullLocal is null || !File.Exists(fullLocal))
        {
            Console.Error.WriteLine($"Workspace file not found or outside workspace: {localPath}");
            return 1;
        }

        var bytes = await File.ReadAllBytesAsync(fullLocal);
        if (bytes.Length > MaxFileBytes)
        {
            Console.Error.WriteLine($"File exceeds 4 MiB OneDrive limit ({bytes.Length} bytes).");
            return 1;
        }

        using var response = await PostMcpAsync(http, mcpUrl, "tools/call", new
        {
            name = "onedrive_upload_file",
            arguments = new
            {
                path = remotePath,
                contentBase64 = Convert.ToBase64String(bytes),
                overwrite
            }
        });

        return EmitToolResult(response);
    }

    private static async Task<int> DownloadAsync(
        HttpClient http, string mcpUrl, string workspace, string remotePath, string localPath)
    {
        var fullLocal = ResolveWorkspaceFile(workspace, localPath);
        if (fullLocal is null)
        {
            Console.Error.WriteLine($"Target path must stay inside workspace: {localPath}");
            return 1;
        }

        using var response = await PostMcpAsync(http, mcpUrl, "tools/call", new
        {
            name = "onedrive_download_file",
            arguments = new
            {
                path = remotePath,
                encoding = "base64"
            }
        });

        if (!TryExtractToolText(response, out var text, out var isError))
        {
            Console.Error.WriteLine("Invalid MCP response from OneDrive connector.");
            return 1;
        }

        if (isError)
        {
            Console.Error.WriteLine(text);
            return 1;
        }

        using var payload = JsonDocument.Parse(text);
        var root = payload.RootElement;
        if (!root.TryGetProperty("contentBase64", out var b64El) || b64El.ValueKind != JsonValueKind.String)
        {
            Console.Error.WriteLine("Download response missing contentBase64.");
            return 1;
        }

        var bytes = Convert.FromBase64String(b64El.GetString()!);
        Directory.CreateDirectory(Path.GetDirectoryName(fullLocal)!);
        await File.WriteAllBytesAsync(fullLocal, bytes);

        var relLocal = Path.GetRelativePath(workspace, fullLocal).Replace('\\', '/');
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            path = root.TryGetProperty("path", out var p) ? p.GetString() : remotePath,
            localPath = relLocal,
            sizeBytes = bytes.Length,
            webUrl = root.TryGetProperty("webUrl", out var u) ? u.GetString() : null
        }));
        return 0;
    }

    private static int EmitToolResult(JsonDocument? response)
    {
        if (!TryExtractToolText(response, out var text, out var isError))
        {
            Console.Error.WriteLine("Invalid MCP response from OneDrive connector.");
            return 1;
        }

        if (isError)
        {
            Console.Error.WriteLine(text);
            return 1;
        }

        Console.WriteLine(text);
        return 0;
    }

    private static bool TryExtractToolText(JsonDocument? response, out string text, out bool isError)
    {
        text = string.Empty;
        isError = false;
        if (response is null) return false;
        var root = response.RootElement;
        if (root.TryGetProperty("error", out var err))
        {
            text = err.GetRawText();
            isError = true;
            return true;
        }
        if (!root.TryGetProperty("result", out var result)) return false;
        isError = result.TryGetProperty("isError", out var ie) && ie.ValueKind == JsonValueKind.True;
        if (result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in content.EnumerateArray())
            {
                if (item.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                {
                    text = t.GetString() ?? string.Empty;
                    return true;
                }
            }
        }
        return false;
    }

    private static async Task<JsonDocument?> PostMcpAsync(HttpClient http, string url, string method, object @params)
    {
        var payload = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params });
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        req.Headers.TryAddWithoutValidation("MCP-Protocol-Version", McpProtocolVersion);

        using var resp = await http.SendAsync(req);
        var raw = await resp.Content.ReadAsStringAsync();
        var dataLines = raw.Split('\n')
            .Where(l => l.StartsWith("data:", StringComparison.Ordinal))
            .Select(l => l[5..].Trim())
            .ToList();
        var jsonText = dataLines.Count > 0 ? string.Join("", dataLines) : raw;
        if (string.IsNullOrWhiteSpace(jsonText)) return null;
        return JsonDocument.Parse(jsonText);
    }

    private static bool TryGetMap(YamlMappingNode parent, string key, out YamlMappingNode? map)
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
                kv.Value is YamlScalarNode v)
            {
                value = v.Value;
                return true;
            }
        }
        value = null;
        return false;
    }
}
