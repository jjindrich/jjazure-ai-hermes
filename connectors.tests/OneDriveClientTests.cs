using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

public sealed class OneDriveClientTests
{
    private static readonly Task<string> Token = Task.FromResult("graph-token");

    [Theory]
    [InlineData("", true, true, "")]
    [InlineData("/", true, true, "")]
    [InlineData("", false, false, "")]
    [InlineData("/Elektřina/faktura.pdf", false, true, "Elektřina/faktura.pdf")]
    [InlineData("Výlety/2026/plán.md", false, true, "Výlety/2026/plán.md")]
    [InlineData("../tajne.txt", false, false, "")]
    [InlineData("a/../b.txt", false, false, "")]
    [InlineData("a//b.txt", false, false, "")]
    [InlineData(@"a\b.txt", false, false, "")]
    [InlineData("folder/bad:name.txt", false, false, "")]
    public void NormalizesAndValidatesPaths(string raw, bool allowRoot, bool expectedValid, string expectedNormalized)
    {
        var ok = OneDriveClient.TryNormalizePath(raw, allowRoot, out _, out var normalized, out var error);
        Assert.Equal(expectedValid, ok);
        if (expectedValid)
        {
            Assert.Equal(expectedNormalized, normalized);
            Assert.Null(error);
        }
        else
        {
            Assert.NotNull(error);
        }
    }

    [Fact]
    public async Task ListsRootAndSubfolderItems()
    {
        using var http = new HttpClient(new FakeHandler((req, _) =>
        {
            Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
            Assert.Contains("/me/drive/root:/Elekt%C5%99ina:/children", req.RequestUri!.AbsoluteUri);
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
            {
                value = new object[]
                {
                    new { id = "1", name = "2026", folder = new { childCount = 3 }, webUrl = "https://onedrive.live.com/f1" },
                    new { id = "2", name = "faktura.pdf", size = 1024, file = new { mimeType = "application/pdf" }, webUrl = "https://onedrive.live.com/f2" }
                }
            }));
        }));

        var client = new OneDriveClient(_ => Token, http);
        var result = await client.ListItemsAsync("Elektřina", 20, default);

        Assert.Equal(HttpStatusCode.OK, result.Status);
        var json = ToJson(result.Body);
        Assert.Equal("Elektřina", json.GetProperty("path").GetString());
        Assert.Equal(2, json.GetProperty("count").GetInt32());
        Assert.Equal("Elektřina/2026", json.GetProperty("items")[0].GetProperty("path").GetString());
        Assert.Equal("folder", json.GetProperty("items")[0].GetProperty("type").GetString());
        Assert.Equal("file", json.GetProperty("items")[1].GetProperty("type").GetString());
    }

    [Fact]
    public async Task CreatesNestedFoldersIdempotentlyAndRejectsFileCollision()
    {
        var calls = new List<string>();
        using var http = new HttpClient(new FakeHandler((req, _) =>
        {
            calls.Add($"{req.Method} {req.RequestUri!.AbsolutePath}");
            if (req.Method == HttpMethod.Post && req.RequestUri.AbsolutePath.EndsWith("/me/drive/root/children"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict));
            if (req.Method == HttpMethod.Get && req.RequestUri.AbsolutePath.Contains("/me/drive/root:/Dokumenty"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { id = "d1", folder = new { childCount = 1 }, webUrl = "https://onedrive.live.com/d1" }));
            if (req.Method == HttpMethod.Post && req.RequestUri.AbsolutePath.Contains("/me/drive/root:/Dokumenty:/children"))
                return Task.FromResult(JsonResponse(HttpStatusCode.Created, new { id = "d2", name = "2026", webUrl = "https://onedrive.live.com/d2" }));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }));

        var client = new OneDriveClient(_ => Token, http);
        var res = await client.CreateFolderAsync("Dokumenty/2026", default);

        Assert.Equal(HttpStatusCode.Created, res.Status);
        var json = ToJson(res.Body);
        Assert.True(json.GetProperty("created").GetBoolean());
        Assert.Equal("Dokumenty/2026", json.GetProperty("path").GetString());
        Assert.Equal(3, calls.Count);
    }

    [Fact]
    public async Task DownloadsFileFollowingRedirectWithoutLeakingGraphToken()
    {
        var payload = "Ahoj z OneDrive!"u8.ToArray();
        using var http = new HttpClient(new FakeHandler((req, _) =>
        {
            var uri = req.RequestUri!.AbsoluteUri;
            if (uri.Contains("?$select="))
            {
                Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    id = "f1",
                    name = "poznamka.md",
                    size = payload.Length,
                    file = new { mimeType = "text/markdown" },
                    webUrl = "https://onedrive.live.com/f1"
                }));
            }
            if (uri.EndsWith(":/content"))
            {
                Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://download.cdn.example/temp-signed-file");
                return Task.FromResult(redirect);
            }
            if (uri == "https://download.cdn.example/temp-signed-file")
            {
                // Critical security invariant: Graph bearer token must NOT be forwarded to CDN redirect.
                Assert.Null(req.Headers.Authorization);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload)
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }));

        var client = new OneDriveClient(_ => Token, http);
        var utf8 = await client.DownloadFileAsync("Poznámky/poznamka.md", "utf8", default);
        Assert.Equal(HttpStatusCode.OK, utf8.Status);
        Assert.Equal("Ahoj z OneDrive!", ToJson(utf8.Body).GetProperty("contentText").GetString());

        var b64 = await client.DownloadFileAsync("Poznámky/poznamka.md", "base64", default);
        Assert.Equal(HttpStatusCode.OK, b64.Status);
        Assert.Equal(Convert.ToBase64String(payload), ToJson(b64.Body).GetProperty("contentBase64").GetString());
    }

    [Fact]
    public async Task UploadsAnyFileWithConflictBehaviorAndSigning()
    {
        string? seenPutUri = null;
        string? seenContentType = null;
        string? seenPatchDesc = null;

        using var http = new HttpClient(new FakeHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put)
            {
                seenPutUri = req.RequestUri!.AbsoluteUri;
                seenContentType = req.Content!.Headers.ContentType?.MediaType;
                return JsonResponse(HttpStatusCode.Created, new { id = "item-99", webUrl = "https://onedrive.live.com/item-99" });
            }
            if (req.Method == HttpMethod.Patch)
            {
                using var doc = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
                seenPatchDesc = doc.RootElement.GetProperty("description").GetString();
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        }));

        var client = new OneDriveClient(_ => Token, http);
        var result = await client.UploadFileAsync(
            path: "Výlety/krkonose.md",
            contentBase64: null,
            contentText: "# Krkonoše\nTrasa 12 km.",
            overwrite: false,
            contentType: null,
            cancellation: default);

        Assert.Equal(HttpStatusCode.Created, result.Status);
        Assert.Contains("conflictBehavior=fail", seenPutUri);
        Assert.Equal("text/markdown", seenContentType);
        Assert.Equal(OneDriveClient.Signature, seenPatchDesc);
        var json = ToJson(result.Body);
        Assert.Equal("JJai", json.GetProperty("uploadedBy").GetString());
        Assert.True(json.GetProperty("signed").GetBoolean());
    }

    [Fact]
    public async Task UploadsBinaryOverwriteAndRejectsOversizedOrAmbiguousContent()
    {
        string? seenPutUri = null;
        using var http = new HttpClient(new FakeHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Put)
            {
                seenPutUri = req.RequestUri!.AbsoluteUri;
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { id = "x1", webUrl = "https://onedrive.live.com/x1" }));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }));

        var client = new OneDriveClient(_ => Token, http);

        var both = await client.UploadFileAsync("a.txt", "QQ==", "A", false, null, default);
        Assert.Equal(HttpStatusCode.BadRequest, both.Status);

        var neither = await client.UploadFileAsync("a.txt", null, null, false, null, default);
        Assert.Equal(HttpStatusCode.BadRequest, neither.Status);

        var tooBig = await client.UploadFileAsync("big.bin", Convert.ToBase64String(new byte[OneDriveClient.MaxFileBytes + 1]), null, false, null, default);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooBig.Status);

        var ok = await client.UploadFileAsync("Elektřina/faktury.xlsx", Convert.ToBase64String("PK\x03\x04"u8.ToArray()), null, overwrite: true, null, default);
        Assert.Equal(HttpStatusCode.OK, ok.Status);
        Assert.Contains("conflictBehavior=replace", seenPutUri);
        Assert.True(ToJson(ok.Body).GetProperty("overwritten").GetBoolean());
    }

    [Fact]
    public async Task SearchesFilesAndExtractsRelativePaths()
    {
        using var http = new HttpClient(new FakeHandler((req, _) =>
        {
            Assert.Contains("search(q='O%27%27Neil')", req.RequestUri!.AbsoluteUri);
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
            {
                value = new object[]
                {
                    new
                    {
                        id = "s1",
                        name = "faktura.pdf",
                        size = 500,
                        file = new { mimeType = "application/pdf" },
                        parentReference = new { path = "/drive/root:/Elekt%C5%99ina" },
                        webUrl = "https://onedrive.live.com/s1"
                    }
                }
            }));
        }));

        var client = new OneDriveClient(_ => Token, http);
        var res = await client.SearchFilesAsync("O'Neil", 10, default);

        Assert.Equal(HttpStatusCode.OK, res.Status);
        var json = ToJson(res.Body);
        Assert.Equal("Elektřina/faktura.pdf", json.GetProperty("items")[0].GetProperty("path").GetString());
    }

    [Fact]
    public void AuthenticatesMcpRequestsWithConstantTimeApiKey()
    {
        var key = new string('a', 64);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["PDF_UPLOAD_API_KEY"] = key })
            .Build();
        var service = new OneDriveService(
            new OneDriveClientProvider(() => new OneDriveClient(_ => Token, new HttpClient())),
            config,
            NullLogger<OneDriveService>.Instance);

        var missing = new DefaultHttpContext();
        Assert.Equal(HttpStatusCode.Unauthorized, service.Authenticate(missing.Request)!.Status);

        var wrong = new DefaultHttpContext();
        wrong.Request.Headers["X-JJai-Upload-Key"] = new string('b', 64);
        Assert.Equal(HttpStatusCode.Unauthorized, service.Authenticate(wrong.Request)!.Status);

        var valid = new DefaultHttpContext();
        valid.Request.Headers["X-JJai-Upload-Key"] = key;
        Assert.Null(service.Authenticate(valid.Request));
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, object body) =>
        new(status) { Content = JsonContent.Create(body) };

    private static JsonElement ToJson(object body) =>
        JsonDocument.Parse(JsonSerializer.Serialize(body)).RootElement.Clone();

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
