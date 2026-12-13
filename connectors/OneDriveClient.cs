using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

public sealed record OneDriveResult(HttpStatusCode Status, object Body, HttpStatusCode? UpstreamStatus = null)
{
    public string? UpstreamDetail { get; init; }

    public static OneDriveResult Error(HttpStatusCode status, string code, HttpStatusCode? upstream = null) =>
        new(status, new { error = code }, upstream);
}

public sealed class OneDriveClient(Func<CancellationToken, Task<string>> getToken, HttpClient http)
{
    internal const string Graph = "https://graph.microsoft.com/v1.0";
    internal const string Signature = "Uložil asistent JJai. — JJai";
    internal const int MaxFileBytes = 4 * 1024 * 1024;
    private const int MaxPathLength = 400;
    private const int MaxSegmentLength = 255;
    private const int MaxPathDepth = 20;

    private static readonly Dictionary<string, string> ExtensionContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".csv"] = "text/csv; charset=utf-8",
        [".txt"] = "text/plain; charset=utf-8",
        [".md"] = "text/markdown; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".xml"] = "application/xml; charset=utf-8",
        [".html"] = "text/html; charset=utf-8",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml",
        [".zip"] = "application/zip"
    };

    public static bool TryNormalizePath(
        string? rawPath,
        bool allowRoot,
        out string[] segments,
        out string normalized,
        out string? error)
    {
        segments = [];
        normalized = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            if (allowRoot) return true;
            error = "invalid_path";
            return false;
        }

        if (rawPath.Contains('\\') || rawPath.Any(c => c is < ' ' or '\x7f'))
        {
            error = "invalid_path";
            return false;
        }

        var trimmed = rawPath.Trim('/');
        if (trimmed.Length == 0)
        {
            if (allowRoot) return true;
            error = "invalid_path";
            return false;
        }

        if (trimmed.Length > MaxPathLength)
        {
            error = "path_too_long";
            return false;
        }

        var parts = trimmed.Split('/');
        if (parts.Length > MaxPathDepth)
        {
            error = "invalid_path";
            return false;
        }

        foreach (var part in parts)
        {
            if (part.Length is 0 or > MaxSegmentLength ||
                part is "." or ".." ||
                part.Trim() != part ||
                part.Any(c => "\"*:<>?|".Contains(c)))
            {
                error = "invalid_path";
                return false;
            }
        }

        segments = parts;
        normalized = string.Join('/', parts);
        return true;
    }

    public async Task<OneDriveResult> ListItemsAsync(string? path, int? top, CancellationToken cancellation)
    {
        if (!TryNormalizePath(path, allowRoot: true, out var segments, out var normalized, out var pathError))
            return BadRequest(pathError!);

        var limit = Math.Clamp(top ?? 50, 1, 200);
        const string select = "id,name,size,lastModifiedDateTime,webUrl,folder,file";
        var url = segments.Length == 0
            ? $"{Graph}/me/drive/root/children?$select={select}&$top={limit}"
            : $"{Graph}/me/drive/root:/{EncodeSegments(segments)}:/children?$select={select}&$top={limit}";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(cancellation));
        using var response = await http.SendAsync(request, cancellation);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return OneDriveResult.Error(HttpStatusCode.NotFound, "folder_not_found");
        if (!response.IsSuccessStatusCode)
            return await GraphErrorAsync(response, cancellation);

        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellation),
            cancellationToken: cancellation);
        var items = new List<object>();
        if (doc.RootElement.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                var name = ReadString(item, "name") ?? string.Empty;
                var isFolder = item.TryGetProperty("folder", out var folderEl) && folderEl.ValueKind == JsonValueKind.Object;
                var childPath = string.IsNullOrEmpty(normalized) ? name : $"{normalized}/{name}";
                int? childCount = isFolder && folderEl.TryGetProperty("childCount", out var cc) && cc.TryGetInt32(out var c)
                    ? c : null;
                string? mimeType = !isFolder && item.TryGetProperty("file", out var fileEl) && fileEl.ValueKind == JsonValueKind.Object
                    ? ReadString(fileEl, "mimeType") : null;
                long? size = item.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out var s) ? s : null;

                items.Add(new
                {
                    name,
                    path = childPath,
                    type = isFolder ? "folder" : "file",
                    size,
                    lastModified = ReadString(item, "lastModifiedDateTime"),
                    webUrl = SafeHttpsUrl(ReadString(item, "webUrl")),
                    childCount,
                    mimeType
                });
            }
        }

        var hasMore = doc.RootElement.TryGetProperty("@odata.nextLink", out _);
        return new OneDriveResult(HttpStatusCode.OK, new
        {
            path = normalized,
            count = items.Count,
            hasMore,
            items
        });
    }

    public async Task<OneDriveResult> CreateFolderAsync(string path, CancellationToken cancellation)
    {
        if (!TryNormalizePath(path, allowRoot: false, out var segments, out var normalized, out var pathError))
            return BadRequest(pathError!);

        string? lastId = null;
        string? lastWebUrl = null;
        var createdLeaf = false;

        for (var i = 0; i < segments.Length; i++)
        {
            var currentSegments = segments[..(i + 1)];
            var parentSegments = segments[..i];
            var folderName = segments[i];
            var createUrl = parentSegments.Length == 0
                ? $"{Graph}/me/drive/root/children"
                : $"{Graph}/me/drive/root:/{EncodeSegments(parentSegments)}:/children";

            using var create = new HttpRequestMessage(HttpMethod.Post, createUrl)
            {
                Content = JsonContent.Create(new Dictionary<string, object>
                {
                    ["name"] = folderName,
                    ["folder"] = new Dictionary<string, object>(),
                    ["@microsoft.graph.conflictBehavior"] = "fail"
                })
            };
            create.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(cancellation));
            using var response = await http.SendAsync(create, cancellation);

            if (response.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK)
            {
                (lastId, lastWebUrl) = await ReadItemAsync(response, cancellation);
                if (i == segments.Length - 1) createdLeaf = true;
                continue;
            }

            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                var verifyUrl = $"{Graph}/me/drive/root:/{EncodeSegments(currentSegments)}?$select=id,folder,webUrl";
                using var verify = new HttpRequestMessage(HttpMethod.Get, verifyUrl);
                verify.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(cancellation));
                using var verified = await http.SendAsync(verify, cancellation);
                if (!verified.IsSuccessStatusCode)
                    return await GraphErrorAsync(verified, cancellation);

                using var item = await JsonDocument.ParseAsync(
                    await verified.Content.ReadAsStreamAsync(cancellation), cancellationToken: cancellation);
                if (!item.RootElement.TryGetProperty("folder", out var folderFacet) ||
                    folderFacet.ValueKind != JsonValueKind.Object)
                    return OneDriveResult.Error(HttpStatusCode.Conflict, "path_is_a_file");

                lastId = ReadString(item.RootElement, "id");
                lastWebUrl = SafeHttpsUrl(ReadString(item.RootElement, "webUrl"));
                continue;
            }

            return await GraphErrorAsync(response, cancellation);
        }

        return new OneDriveResult(
            createdLeaf ? HttpStatusCode.Created : HttpStatusCode.OK,
            new { path = normalized, created = createdLeaf, id = lastId, webUrl = lastWebUrl });
    }

    public async Task<OneDriveResult> DownloadFileAsync(string path, string? encoding, CancellationToken cancellation)
    {
        if (!TryNormalizePath(path, allowRoot: false, out var segments, out var normalized, out var pathError))
            return BadRequest(pathError!);

        var mode = string.IsNullOrWhiteSpace(encoding) ? "base64" : encoding.Trim().ToLowerInvariant();
        if (mode is not ("base64" or "utf8"))
            return BadRequest("invalid_encoding");

        var encoded = EncodeSegments(segments);
        var metaUrl = $"{Graph}/me/drive/root:/{encoded}?$select=id,name,size,file,folder,webUrl";
        using var metaReq = new HttpRequestMessage(HttpMethod.Get, metaUrl);
        metaReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(cancellation));
        using var metaResp = await http.SendAsync(metaReq, cancellation);
        if (metaResp.StatusCode == HttpStatusCode.NotFound)
            return OneDriveResult.Error(HttpStatusCode.NotFound, "file_not_found");
        if (!metaResp.IsSuccessStatusCode)
            return await GraphErrorAsync(metaResp, cancellation);

        string filename;
        string? mimeType = null;
        string? webUrl;
        using (var metaDoc = await JsonDocument.ParseAsync(
                   await metaResp.Content.ReadAsStreamAsync(cancellation), cancellationToken: cancellation))
        {
            var root = metaDoc.RootElement;
            if (root.TryGetProperty("folder", out var folderEl) && folderEl.ValueKind == JsonValueKind.Object)
                return BadRequest("path_is_a_folder");

            if (root.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out var declaredSize) &&
                declaredSize > MaxFileBytes)
                return OneDriveResult.Error(HttpStatusCode.RequestEntityTooLarge, "file_too_large");

            filename = ReadString(root, "name") ?? segments[^1];
            webUrl = SafeHttpsUrl(ReadString(root, "webUrl"));
            if (root.TryGetProperty("file", out var fileEl) && fileEl.ValueKind == JsonValueKind.Object)
                mimeType = ReadString(fileEl, "mimeType");
        }

        var contentUrl = $"{Graph}/me/drive/root:/{encoded}:/content";
        using var dlReq = new HttpRequestMessage(HttpMethod.Get, contentUrl);
        dlReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(cancellation));
        using var firstResp = await http.SendAsync(dlReq, HttpCompletionOption.ResponseHeadersRead, cancellation);

        HttpResponseMessage contentResp = firstResp;
        HttpResponseMessage? redirectedResp = null;
        try
        {
            if (firstResp.StatusCode is HttpStatusCode.Found or HttpStatusCode.MovedPermanently
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                var location = firstResp.Headers.Location;
                if (location is null || !location.IsAbsoluteUri || location.Scheme != Uri.UriSchemeHttps)
                    return OneDriveResult.Error(HttpStatusCode.BadGateway, "onedrive_redirect_invalid");

                // Pre-authenticated download URL must never receive the Graph bearer token.
                using var followReq = new HttpRequestMessage(HttpMethod.Get, location);
                redirectedResp = await http.SendAsync(followReq, HttpCompletionOption.ResponseHeadersRead, cancellation);
                contentResp = redirectedResp;
            }

            if (contentResp.StatusCode == HttpStatusCode.NotFound)
                return OneDriveResult.Error(HttpStatusCode.NotFound, "file_not_found");
            if (!contentResp.IsSuccessStatusCode)
                return await GraphErrorAsync(contentResp, cancellation);

            await using var stream = await contentResp.Content.ReadAsStreamAsync(cancellation);
            using var ms = new MemoryStream();
            var buffer = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellation)) > 0)
            {
                if (ms.Length + read > MaxFileBytes)
                    return OneDriveResult.Error(HttpStatusCode.RequestEntityTooLarge, "file_too_large");
                ms.Write(buffer, 0, read);
            }

            var bytes = ms.ToArray();
            if (mode == "utf8")
            {
                string text;
                try
                {
                    text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
                }
                catch (DecoderFallbackException)
                {
                    return OneDriveResult.Error(HttpStatusCode.UnprocessableEntity, "not_valid_utf8");
                }

                return new OneDriveResult(HttpStatusCode.OK, new
                {
                    path = normalized,
                    filename,
                    sizeBytes = bytes.Length,
                    mimeType,
                    webUrl,
                    encoding = "utf8",
                    contentText = text
                });
            }

            return new OneDriveResult(HttpStatusCode.OK, new
            {
                path = normalized,
                filename,
                sizeBytes = bytes.Length,
                mimeType,
                webUrl,
                encoding = "base64",
                contentBase64 = Convert.ToBase64String(bytes)
            });
        }
        finally
        {
            redirectedResp?.Dispose();
        }
    }

    public async Task<OneDriveResult> UploadFileAsync(
        string path,
        string? contentBase64,
        string? contentText,
        bool overwrite,
        string? contentType,
        CancellationToken cancellation)
    {
        if (!TryNormalizePath(path, allowRoot: false, out var segments, out var normalized, out var pathError))
            return BadRequest(pathError!);

        var hasBase64 = contentBase64 is not null;
        var hasText = contentText is not null;
        if (hasBase64 == hasText)
            return BadRequest("provide_either_contentBase64_or_contentText");

        byte[] bytes;
        if (hasBase64)
        {
            if (contentBase64!.Length % 4 != 0 ||
                contentBase64.Any(char.IsWhiteSpace) ||
                (contentBase64.Length > 0 && !System.Buffers.Text.Base64.IsValid(contentBase64)))
                return BadRequest("invalid_base64");

            // Guard before decoding huge base64 inputs.
            if ((contentBase64.Length / 4L) * 3L > MaxFileBytes + 3)
                return OneDriveResult.Error(HttpStatusCode.RequestEntityTooLarge, "file_too_large");

            bytes = contentBase64.Length == 0 ? [] : Convert.FromBase64String(contentBase64);
        }
        else
        {
            bytes = Encoding.UTF8.GetBytes(contentText!);
        }

        if (bytes.Length > MaxFileBytes)
            return OneDriveResult.Error(HttpStatusCode.RequestEntityTooLarge, "file_too_large");

        var filename = segments[^1];
        var mediaType = ResolveContentType(contentType, filename);
        if (mediaType is null)
            return BadRequest("invalid_content_type");

        // Simple upload (<= 4 MiB). Personal OneDrive rejects upload-session PUTs to
        // my.microsoftpersonalcontent.com with 401 BadContextToken, and the bearer token stays on Graph.
        var conflict = overwrite ? "replace" : "fail";
        var uploadUrl = $"{Graph}/me/drive/root:/{EncodeSegments(segments)}:/content" +
            $"?@microsoft.graph.conflictBehavior={conflict}";

        using var upload = new HttpRequestMessage(HttpMethod.Put, uploadUrl) { Content = new ByteArrayContent(bytes) };
        upload.Content.Headers.ContentType = mediaType;
        upload.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(cancellation));
        using var uploaded = await http.SendAsync(upload, cancellation);
        if (uploaded.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created))
            return await GraphErrorAsync(uploaded, cancellation);

        var (itemId, webUrl) = await ReadItemAsync(uploaded, cancellation);
        var signed = itemId is not null && await SignAsync(itemId, cancellation);
        var status = uploaded.StatusCode == HttpStatusCode.Created ? HttpStatusCode.Created : HttpStatusCode.OK;
        return new OneDriveResult(status, new
        {
            path = normalized,
            filename,
            sizeBytes = bytes.Length,
            overwritten = overwrite && uploaded.StatusCode == HttpStatusCode.OK,
            uploadedBy = "JJai",
            signed,
            webUrl
        });
    }

    public async Task<OneDriveResult> SearchFilesAsync(string query, int? top, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 200 || query.Any(c => c is < ' ' or '\x7f'))
            return BadRequest("invalid_query");

        var limit = Math.Clamp(top ?? 25, 1, 100);
        var escaped = Uri.EscapeDataString(query.Trim().Replace("'", "''", StringComparison.Ordinal));
        const string select = "id,name,size,lastModifiedDateTime,webUrl,folder,file,parentReference";
        var url = $"{Graph}/me/drive/root/search(q='{escaped}')?$select={select}&$top={limit}";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(cancellation));
        using var response = await http.SendAsync(request, cancellation);
        if (!response.IsSuccessStatusCode)
            return await GraphErrorAsync(response, cancellation);

        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellation),
            cancellationToken: cancellation);
        var items = new List<object>();
        if (doc.RootElement.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                var name = ReadString(item, "name") ?? string.Empty;
                var isFolder = item.TryGetProperty("folder", out var folderEl) && folderEl.ValueKind == JsonValueKind.Object;
                var parentPath = item.TryGetProperty("parentReference", out var parentEl) && parentEl.ValueKind == JsonValueKind.Object
                    ? ReadString(parentEl, "path") : null;
                var relPath = CombineParentPath(parentPath, name);
                long? size = item.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out var s) ? s : null;

                items.Add(new
                {
                    name,
                    path = relPath,
                    type = isFolder ? "folder" : "file",
                    size,
                    lastModified = ReadString(item, "lastModifiedDateTime"),
                    webUrl = SafeHttpsUrl(ReadString(item, "webUrl"))
                });
            }
        }

        return new OneDriveResult(HttpStatusCode.OK, new
        {
            query = query.Trim(),
            count = items.Count,
            items
        });
    }

    internal static string? ReadString(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    internal static async Task<(string? Id, string? WebUrl)> ReadItemAsync(
        HttpResponseMessage response, CancellationToken cancellation)
    {
        try
        {
            using var item = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellation),
                cancellationToken: cancellation);
            return (ReadString(item.RootElement, "id") is { Length: > 0 } id ? id : null,
                SafeHttpsUrl(ReadString(item.RootElement, "webUrl")));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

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

    private static string EncodeSegments(string[] segments) =>
        string.Join('/', segments.Select(Uri.EscapeDataString));

    private static string? SafeHttpsUrl(string? raw) =>
        Uri.TryCreate(raw, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps
            ? url.AbsoluteUri : null;

    private static string CombineParentPath(string? parentPath, string name)
    {
        if (string.IsNullOrEmpty(parentPath)) return name;
        const string marker = "root:";
        var idx = parentPath.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        var rel = idx >= 0 ? parentPath[(idx + marker.Length)..] : parentPath;
        rel = Uri.UnescapeDataString(rel).Trim('/');
        return string.IsNullOrEmpty(rel) ? name : $"{rel}/{name}";
    }

    private static MediaTypeHeaderValue? ResolveContentType(string? requested, string filename)
    {
        if (!string.IsNullOrWhiteSpace(requested))
            return MediaTypeHeaderValue.TryParse(requested.Trim(), out var parsed) ? parsed : null;

        var ext = Path.GetExtension(filename);
        var resolved = !string.IsNullOrEmpty(ext) && ExtensionContentTypes.TryGetValue(ext, out var mapped)
            ? mapped
            : "application/octet-stream";
        return MediaTypeHeaderValue.Parse(resolved);
    }

    private static OneDriveResult BadRequest(string code) => OneDriveResult.Error(HttpStatusCode.BadRequest, code);

    internal static async Task<OneDriveResult> GraphErrorAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        if (response.StatusCode == HttpStatusCode.Conflict)
            return OneDriveResult.Error(HttpStatusCode.Conflict, "file_already_exists");
        if (response.StatusCode == HttpStatusCode.NotFound)
            return OneDriveResult.Error(HttpStatusCode.NotFound, "item_not_found");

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
        return OneDriveResult.Error(HttpStatusCode.BadGateway, "onedrive_request_failed", response.StatusCode) with
        {
            UpstreamDetail = detail
        };
    }
}
