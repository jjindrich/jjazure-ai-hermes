using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

public sealed record UploadResult(HttpStatusCode Status, object Body, HttpStatusCode? UpstreamStatus = null)
{
    public string? UpstreamDetail { get; init; }

    public static UploadResult Error(HttpStatusCode status, string code, HttpStatusCode? upstream = null) =>
        new(status, new { error = code }, upstream);
}

public sealed class PdfUploader(
    IReadOnlyDictionary<string, string> folders,
    Func<CancellationToken, Task<string>> getToken,
    HttpClient http)
{
    internal const string Graph = "https://graph.microsoft.com/v1.0";
    internal const string Signature = "Uložil asistent JJai. — JJai";
    private const int MaxPdfBytes = 4 * 1024 * 1024;
    private const int MaxRequestBytes = (MaxPdfBytes + 2) / 3 * 4 + 2048;

    internal IReadOnlyDictionary<string, string> Folders => folders;
    internal Func<CancellationToken, Task<string>> GetToken => getToken;
    internal HttpClient Http => http;

    public IReadOnlyCollection<string> FolderAliases => [.. folders.Keys];

    public static IReadOnlyDictionary<string, string> ParseFolders(string json)
    {
        var map = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        if (map is null || map.Count == 0 || map.Any(pair =>
            !Regex.IsMatch(pair.Key, @"\A[a-z][a-z0-9-]{0,39}\z") ||
            pair.Value is null || !Regex.IsMatch(pair.Value, @"\A[A-Za-z0-9!_-]+\z")))
            throw new InvalidOperationException("Invalid folder alias or OneDrive item ID");
        return map;
    }

    public async Task<UploadResult> UploadAsync(Stream body, CancellationToken cancellation)
    {
        using var input = new MemoryStream();
        var chunk = new byte[8192];
        int count;
        while ((count = await body.ReadAsync(chunk, cancellation)) != 0)
        {
            if (input.Length + count > MaxRequestBytes)
                return UploadResult.Error(HttpStatusCode.RequestEntityTooLarge, "request_too_large");
            input.Write(chunk, 0, count);
        }
        if (input.Length == 0) return BadRequest("missing_body");

        JsonDocument parsed;
        try { parsed = JsonDocument.Parse(input.GetBuffer().AsMemory(0, (int)input.Length)); }
        catch (JsonException) { return BadRequest("invalid_json"); }
        using var document = parsed;
        var data = document.RootElement;
        if (data.ValueKind != JsonValueKind.Object || data.EnumerateObject().Any(p =>
            p.Name is not ("folder" or "filename" or "contentBase64")))
            return BadRequest("invalid_request");

        var folder = ReadString(data, "folder");
        if (folder is null || !folders.TryGetValue(folder, out var id)) return BadRequest("unknown_folder");
        var filename = ReadString(data, "filename");
        if (filename is null || filename.Length is <= 4 or > 150 ||
            !filename.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ||
            filename.Trim() != filename || filename.Any(c => c is < ' ' or '\x7f' || "\"*:<>?/\\|".Contains(c)))
            return BadRequest("invalid_filename");
        var encoded = ReadString(data, "contentBase64");
        if (encoded is null || encoded.Length == 0 || encoded.Length % 4 != 0 ||
            encoded.Any(char.IsWhiteSpace) || !System.Buffers.Text.Base64.IsValid(encoded))
            return BadRequest("invalid_base64");
        var pdf = Convert.FromBase64String(encoded);
        if (pdf.Length > MaxPdfBytes)
            return UploadResult.Error(HttpStatusCode.RequestEntityTooLarge, "pdf_too_large");
        if (!LooksLikePdf(pdf)) return BadRequest("invalid_pdf");

        // Simple upload (PDFs are at most 4 MiB). Personal OneDrive rejects upload-session PUTs to
        // my.microsoftpersonalcontent.com with 401 BadContextToken, and the bearer token stays on Graph.
        var path = $"{Graph}/me/drive/items/{Uri.EscapeDataString(id)}:/{Uri.EscapeDataString(filename)}:/content" +
            "?@microsoft.graph.conflictBehavior=fail";
        using var upload = new HttpRequestMessage(HttpMethod.Put, path) { Content = new ByteArrayContent(pdf) };
        upload.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        upload.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(cancellation));
        using var uploaded = await http.SendAsync(upload, cancellation);
        if (uploaded.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created))
            return await GraphErrorAsync(uploaded, cancellation);
        var (itemId, webUrl) = await ReadItemAsync(uploaded, cancellation);
        var signed = itemId is not null && await SignAsync(itemId, cancellation);
        return new UploadResult(HttpStatusCode.Created, new { folder, filename, uploadedBy = "JJai", signed, webUrl });
    }

    // The file is already stored at this point, so an unreadable response must not turn success into an error.
    internal static async Task<(string? Id, string? WebUrl)> ReadItemAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        try
        {
            using var item = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellation),
                cancellationToken: cancellation);
            var webUrl = Uri.TryCreate(ReadString(item.RootElement, "webUrl"), UriKind.Absolute, out var url) &&
                url.Scheme == Uri.UriSchemeHttps ? url.AbsoluteUri : null;
            return (ReadString(item.RootElement, "id") is { Length: > 0 } id ? id : null, webUrl);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    // Signs the stored file in its OneDrive description; failure is reported as signed=false, not as a failed upload.
    internal async Task<bool> SignAsync(string itemId, CancellationToken cancellation)
    {
        try
        {
            using var patch = new HttpRequestMessage(HttpMethod.Patch, $"{Graph}/me/drive/items/{Uri.EscapeDataString(itemId)}")
            {
                Content = JsonContent.Create(new { description = Signature })
            };
            patch.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(cancellation));
            using var response = await http.SendAsync(patch, cancellation);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or OAuthException or InvalidOperationException ||
            (e is OperationCanceledException && !cancellation.IsCancellationRequested))
        {
            return false;
        }
    }

    internal static string? ReadString(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    private static bool LooksLikePdf(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 9 || !bytes.StartsWith("%PDF-"u8) || !char.IsAsciiDigit((char)bytes[5]) ||
            bytes[6] != '.' || !char.IsAsciiDigit((char)bytes[7]) || bytes[8] is not (10 or 13)) return false;
        return bytes[^Math.Min(bytes.Length, 1024)..].TrimEnd(" \t\r\n\f\v"u8).EndsWith("%%EOF"u8);
    }

    private static UploadResult BadRequest(string code) => UploadResult.Error(HttpStatusCode.BadRequest, code);

    // Keeps Graph's error code and request ID for the log only; neither is returned to the caller.
    internal static async Task<UploadResult> GraphErrorAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        if (response.StatusCode == HttpStatusCode.Conflict)
            return UploadResult.Error(HttpStatusCode.Conflict, "file_already_exists");
        string? code = null;
        try
        {
            using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellation),
                cancellationToken: cancellation);
            code = body.RootElement.TryGetProperty("error", out var error) ? ReadString(error, "code") : null;
        }
        catch (JsonException) { }
        var requestId = response.Headers.TryGetValues("request-id", out var ids) ? ids.FirstOrDefault() : null;
        var detail = $"{(code is not null && Regex.IsMatch(code, @"\A[A-Za-z0-9_.-]{1,64}\z") ? code : "-")} " +
            $"request-id={(Guid.TryParse(requestId, out var id) ? id : "-")}";
        return UploadResult.Error(HttpStatusCode.BadGateway, "onedrive_upload_failed", response.StatusCode) with
        {
            UpstreamDetail = detail
        };
    }
}
