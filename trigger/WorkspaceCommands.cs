using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JJai.EmailTrigger;

public static partial class WorkspaceCommands
{
    public const int MaxContentChars = 200_000;
    private static readonly byte[] PdfMagic = "%PDF-"u8.ToArray();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string PdfName(string? value)
    {
        var name = (value ?? string.Empty).Trim();
        if (name.Length > 0 && !name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            name += ".pdf";

        if (name.Length <= 4 || name.Length > 150 || name.StartsWith('.') || BadNameChars().IsMatch(name))
        {
            throw new ArgumentException(
                "invalid filename: use a plain name ending in .pdf, at most 150 characters, "
              + "without a folder path or any of \" * : < > ? / \\ |");
        }

        return name;
    }

    public static string ExcelName(string? value)
    {
        var name = (value ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(name))
            name = "faktury-elektrina.xlsx";
        if (!name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            name += ".xlsx";

        if (name.Length <= 5 || name.Length > 150 || name.StartsWith('.') || BadNameChars().IsMatch(name))
        {
            throw new ArgumentException(
                "invalid filename: use a plain name ending in .xlsx, at most 150 characters, "
              + "without a folder path or any of \" * : < > ? / \\ |");
        }

        return name;
    }

    public static string FolderAlias(string? value)
    {
        var input = value ?? string.Empty;
        var ascii = new StringBuilder(input.Length);
        foreach (var raw in input)
        {
            var ch = FoldDiacritic(raw);
            if (ch < 128)
                ascii.Append(char.ToLowerInvariant(ch));
        }

        var alias = NonAliasChars().Replace(ascii.ToString().Trim(), "-").Trim('-');
        if (!ValidFolderAlias().IsMatch(alias))
            throw new ArgumentException("folder is required: an approved OneDrive folder alias such as elektrina");

        return alias;
    }

    // Explicit Latin diacritic folding so folder normalization does not depend on libicu under InvariantGlobalization.
    private static char FoldDiacritic(char ch) => ch switch
    {
        'á' or 'à' or 'â' or 'ä' or 'ã' or 'å' or 'ă' or 'ą' or 'Á' or 'À' or 'Â' or 'Ä' or 'Ã' or 'Å' or 'Ă' or 'Ą' => 'a',
        'č' or 'ć' or 'ç' or 'ĉ' or 'ċ' or 'Č' or 'Ć' or 'Ç' or 'Ĉ' or 'Ċ' => 'c',
        'ď' or 'đ' or 'Ď' or 'Đ' => 'd',
        'é' or 'ě' or 'è' or 'ê' or 'ë' or 'ē' or 'ę' or 'É' or 'Ě' or 'È' or 'Ê' or 'Ë' or 'Ē' or 'Ę' => 'e',
        'í' or 'ì' or 'î' or 'ï' or 'ī' or 'į' or 'Í' or 'Ì' or 'Î' or 'Ï' or 'Ī' or 'Į' => 'i',
        'ľ' or 'ĺ' or 'ł' or 'Ľ' or 'Ĺ' or 'Ł' => 'l',
        'ň' or 'ń' or 'ñ' or 'Ň' or 'Ń' or 'Ñ' => 'n',
        'ó' or 'ò' or 'ô' or 'ö' or 'õ' or 'ø' or 'ő' or 'Ó' or 'Ò' or 'Ô' or 'Ö' or 'Õ' or 'Ø' or 'Ő' => 'o',
        'ř' or 'ŕ' or 'Ř' or 'Ŕ' => 'r',
        'š' or 'ś' or 'ş' or 'Š' or 'Ś' or 'Ş' => 's',
        'ť' or 'ţ' or 'Ť' or 'Ţ' => 't',
        'ú' or 'ů' or 'ù' or 'û' or 'ü' or 'ū' or 'ű' or 'Ú' or 'Ů' or 'Ù' or 'Û' or 'Ü' or 'Ū' or 'Ű' => 'u',
        'ý' or 'ÿ' or 'Ý' or 'Ÿ' => 'y',
        'ž' or 'ź' or 'ż' or 'Ž' or 'Ź' or 'Ż' => 'z',
        _ => ch,
    };

    public static string ResolveInWorkspace(string workspaceRoot, string? rawPath)
    {
        var raw = (rawPath ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(raw))
            throw new ArgumentException("path is required");

        Directory.CreateDirectory(workspaceRoot);
        var rootFull = Path.GetFullPath(workspaceRoot);
        var candidate = Path.IsPathRooted(raw) ? raw : Path.Combine(rootFull, raw);
        var resolved = Path.GetFullPath(candidate);

        var rootPrefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(resolved, rootFull, comparison) && !resolved.StartsWith(rootPrefix, comparison))
            throw new ArgumentException($"path must be inside the workspace {rootFull}");

        return resolved;
    }

    public static double ParseNumber(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var el) ||
            el.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.True or JsonValueKind.False)
        {
            throw new ArgumentException($"{name} must be a number");
        }

        double num;
        if (el.ValueKind == JsonValueKind.Number)
        {
            num = el.GetDouble();
        }
        else
        {
            var cleaned = (el.GetString() ?? string.Empty)
                .Trim()
                .Replace(" ", string.Empty)
                .Replace("\u00a0", string.Empty)
                .Replace(",", ".");
            if (!double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out num))
                throw new ArgumentException($"{name} must be a number");
        }

        if (double.IsNaN(num) || double.IsInfinity(num) || Math.Abs(num) > 10_000_000)
            throw new ArgumentException($"{name} is out of range");

        return num;
    }

    public static string CreatePdf(TriggerOptions options, JsonElement args)
    {
        try
        {
            var filename = PdfName(GetStr(args, "filename"));
            var title = GetStr(args, "title").Trim();
            var content = GetStr(args, "content");
            if (string.IsNullOrWhiteSpace(content))
                throw new ArgumentException("content is required");
            if (content.Length > MaxContentChars)
                throw new ArgumentException($"content is longer than {MaxContentChars} characters");

            var language = GetStr(args, "language").ToLowerInvariant();
            if (string.IsNullOrEmpty(language))
                language = "cs";

            var overwrite = args.TryGetProperty("overwrite", out var owEl) && owEl.ValueKind == JsonValueKind.True;
            var target = ResolveInWorkspace(options.Workspace, filename);
            if (File.Exists(target) && !overwrite)
                throw new ArgumentException($"{filename} already exists in the workspace; choose another name or set overwrite");

            var pages = WorkspacePdfBuilder.BuildPdf(target, title, content, language, options.FontDir);
            var size = new FileInfo(target).Length;
            if (size > TriggerOptions.MaxPdfBytes)
            {
                return JsonSerializer.Serialize(new
                {
                    success = false,
                    error = "the PDF is larger than 4 MiB and cannot be sent to OneDrive",
                    path = filename,
                    bytes = size,
                }, JsonOpts);
            }

            return JsonSerializer.Serialize(new
            {
                success = true,
                path = filename,
                absolute_path = target,
                bytes = size,
                pages,
                signed_by = WorkspacePdfBuilder.Signature,
            }, JsonOpts);
        }
        catch (ArgumentException ex)
        {
            return ErrorJson(ex.Message);
        }
        catch (Exception ex)
        {
            return ErrorJson($"PDF creation failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public static string ListFiles(TriggerOptions options)
    {
        Directory.CreateDirectory(options.Workspace);
        var root = Path.GetFullPath(options.Workspace);
        var files = new List<object>();

        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal))
        {
            var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (rel.Split('/').Any(part => part.StartsWith('.')))
                continue;

            var info = new FileInfo(path);
            if (info.LinkTarget is not null)
                continue;

            files.Add(new
            {
                path = rel,
                bytes = info.Length,
                modified = info.LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ss+00:00", CultureInfo.InvariantCulture),
            });

            if (files.Count >= 200)
                break;
        }

        return JsonSerializer.Serialize(new { success = true, workspace = root, files }, JsonOpts);
    }

    public static string PrepareUpload(TriggerOptions options, JsonElement args)
    {
        try
        {
            var rawPath = GetStr(args, "path");
            var source = ResolveInWorkspace(options.Workspace, rawPath);
            var folder = FolderAlias(GetStr(args, "folder"));
            var filenameArg = GetStr(args, "filename");
            var filename = PdfName(string.IsNullOrEmpty(filenameArg) ? Path.GetFileName(source) : filenameArg);

            if (!File.Exists(source))
                throw new ArgumentException($"file not found in the workspace: {rawPath}");

            var info = new FileInfo(source);
            if (info.Length > TriggerOptions.MaxPdfBytes)
                throw new ArgumentException("the file is larger than 4 MiB");

            var data = File.ReadAllBytes(source);
            if (!data.AsSpan().StartsWith(PdfMagic))
                throw new ArgumentException("only PDF files can be sent to OneDrive; create one with workspace_create_pdf");

            var relSource = Path.GetRelativePath(Path.GetFullPath(options.Workspace), source).Replace('\\', '/');
            return JsonSerializer.Serialize(new
            {
                success = true,
                folder,
                filename,
                source = relSource,
                contentBase64 = Convert.ToBase64String(data),
            }, JsonOpts);
        }
        catch (ArgumentException ex)
        {
            return ErrorJson(ex.Message);
        }
    }

    public static string ValidateExcel(JsonElement args)
    {
        try
        {
            var folder = FolderAlias(GetStr(args, "folder"));
            var filename = ExcelName(GetStr(args, "filename"));
            var period = GetStr(args, "period").Trim();
            if (period.Length == 0 || period.Length > 120)
                throw new ArgumentException("period is required (1-120 characters)");

            var amount = ParseNumber(args, "amount");
            var consumptionKwh = ParseNumber(args, "consumptionKwh");
            if (consumptionKwh < 0)
                throw new ArgumentException("consumptionKwh must be non-negative");

            var arguments = new
            {
                folder,
                filename,
                period,
                amount = Math.Round(amount, 2, MidpointRounding.AwayFromZero),
                consumptionKwh = Math.Round(consumptionKwh, 3, MidpointRounding.AwayFromZero),
                supplier = Trunc(GetStr(args, "supplier").Trim(), 200),
                invoiceNumber = Trunc(GetStr(args, "invoiceNumber").Trim(), 100),
                dueDate = Trunc(GetStr(args, "dueDate").Trim(), 60),
                pdfFilename = Trunc(GetStr(args, "pdfFilename").Trim(), 160),
            };

            return JsonSerializer.Serialize(new { success = true, folder, filename, arguments }, JsonOpts);
        }
        catch (ArgumentException ex)
        {
            return ErrorJson(ex.Message);
        }
    }

    public static async Task<int> ProbeMcpAsync(string mcpConfigPath, string[] names)
    {
        var raw = await File.ReadAllTextAsync(mcpConfigPath, Encoding.UTF8);
        using var doc = JsonDocument.Parse(raw);
        var servers = doc.RootElement.GetProperty("mcpServers");
        var body = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 1,
            method = "initialize",
            @params = new
            {
                protocolVersion = "2025-06-18",
                capabilities = new { },
                clientInfo = new { name = "jjai-deploy", version = "1" },
            },
        });

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        foreach (var name in names)
        {
            var url = servers.GetProperty(name).GetProperty("url").GetString()!;
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("Accept", "application/json, text/event-stream");
            using var resp = await http.SendAsync(req);
            resp.EnsureSuccessStatusCode();
            var text = await resp.Content.ReadAsStringAsync();
            var sseData = string.Concat(text.Split('\n')
                .Where(l => l.StartsWith("data:", StringComparison.Ordinal))
                .Select(l => l[5..]));
            using var parsed = JsonDocument.Parse(string.IsNullOrWhiteSpace(sseData) ? text : sseData);
            var serverName = parsed.RootElement
                .GetProperty("result")
                .GetProperty("serverInfo")
                .GetProperty("name")
                .GetString();
            Console.WriteLine($"MCP connector {name}: {serverName}");
        }

        return 0;
    }

    private static string GetStr(JsonElement obj, string prop)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(prop, out var el) ||
            el.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return string.Empty;
        }
        return el.ValueKind == JsonValueKind.String ? el.GetString() ?? string.Empty : el.ToString();
    }

    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..max];

    private static string ErrorJson(string message) =>
        JsonSerializer.Serialize(new { success = false, error = message }, JsonOpts);

    [GeneratedRegex("[\"*:<>?/\\\\|\\x00-\\x1f\\x7f]")]
    private static partial Regex BadNameChars();

    [GeneratedRegex(@"[^a-z0-9-]+")]
    private static partial Regex NonAliasChars();

    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,39}$")]
    private static partial Regex ValidFolderAlias();
}
