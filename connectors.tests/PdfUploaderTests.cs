using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Xunit;

public sealed class PdfUploaderTests
{
    private static readonly byte[] Pdf = "%PDF-1.4\n%%EOF\n"u8.ToArray();
    private static readonly IReadOnlyDictionary<string, string> Folders =
        PdfUploader.ParseFolders("""{"elektrina":"ABCD!123"}""");

    [Fact]
    public async Task UploadsIntoConfiguredFolderWithoutOverwriteAndSigns()
    {
        var calls = 0;
        using var client = new HttpClient(new Handler(async (request, cancellation) =>
        {
            Assert.Equal("graph.microsoft.com", request.RequestUri!.Host);
            Assert.Equal("Bearer example-token", request.Headers.Authorization?.ToString());
            switch (++calls)
            {
                case 1:
                    Assert.Equal(HttpMethod.Put, request.Method);
                    Assert.Equal("/v1.0/me/drive/items/ABCD%21123:/faktura%201.pdf:/content", request.RequestUri.AbsolutePath);
                    Assert.Equal("?@microsoft.graph.conflictBehavior=fail", request.RequestUri.Query);
                    Assert.Equal("application/pdf", request.Content!.Headers.ContentType?.MediaType);
                    Assert.Equal(Pdf, await request.Content.ReadAsByteArrayAsync(cancellation));
                    return new HttpResponseMessage(HttpStatusCode.Created)
                    {
                        Content = JsonContent.Create(new { id = "ITEM!s1", webUrl = "https://1drv.ms/b/s!test" })
                    };
                case 2:
                    Assert.Equal(HttpMethod.Patch, request.Method);
                    Assert.Equal("/v1.0/me/drive/items/ITEM%21s1", request.RequestUri.AbsolutePath);
                    var signature = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellation);
                    Assert.Equal(PdfUploader.Signature, signature.GetProperty("description").GetString());
                    return new HttpResponseMessage(HttpStatusCode.OK);
                default:
                    throw new InvalidOperationException("Unexpected HTTP request");
            }
        }));

        var result = await Upload(client);

        Assert.Equal(HttpStatusCode.Created, result.Status);
        var response = JsonSerializer.SerializeToElement(result.Body);
        Assert.Equal("JJai", response.GetProperty("uploadedBy").GetString());
        Assert.True(response.GetProperty("signed").GetBoolean());
        Assert.Equal("https://1drv.ms/b/s!test", response.GetProperty("webUrl").GetString());
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("not json", 1)]
    [InlineData("""{"id":"ITEM"}""", 2)]
    public async Task ReportsStoredFileAsUnsignedWhenItCannotBeSigned(string uploadResponse, int expectedCalls)
    {
        var calls = 0;
        using var client = new HttpClient(new Handler((_, _) => Task.FromResult(++calls == 1
            ? new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent(uploadResponse) }
            : new HttpResponseMessage(HttpStatusCode.BadRequest))));

        var result = await Upload(client);

        Assert.Equal(HttpStatusCode.Created, result.Status);
        var response = JsonSerializer.SerializeToElement(result.Body);
        Assert.False(response.GetProperty("signed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("webUrl").ValueKind);
        Assert.Equal(expectedCalls, calls);
    }

    [Fact]
    public async Task ReportsExistingFileAsConflictWithoutRetry()
    {
        var calls = 0;
        using var client = new HttpClient(new Handler((_, _) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict));
        }));

        var result = await Upload(client);

        Assert.Equal(HttpStatusCode.Conflict, result.Status);
        Assert.Contains("file_already_exists", JsonSerializer.Serialize(result.Body));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task KeepsGraphErrorDetailsOutOfTheResponse()
    {
        var requestId = Guid.NewGuid();
        using var client = new HttpClient(new Handler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent("""{"error":{"code":"accessDenied","message":"secret detail"}}""")
            };
            response.Headers.Add("request-id", requestId.ToString());
            return Task.FromResult(response);
        }));

        var result = await Upload(client);

        Assert.Equal(HttpStatusCode.BadGateway, result.Status);
        Assert.Equal(HttpStatusCode.Forbidden, result.UpstreamStatus);
        Assert.Equal($"accessDenied request-id={requestId}", result.UpstreamDetail);
        Assert.Equal("""{"error":"onedrive_upload_failed"}""", JsonSerializer.Serialize(result.Body));
    }

    [Theory]
    [InlineData("/Test/Elektrina", "faktura.pdf", true)]
    [InlineData("constructor", "faktura.pdf", true)]
    [InlineData("elektrina", "../faktura.pdf", true)]
    [InlineData("elektrina", "faktura.pdf", false)]
    public async Task RejectsInvalidInputsBeforeReadingCredentials(string folder, string filename, bool validPdf)
    {
        using var client = new HttpClient();
        using var body = Body(folder, filename, validPdf ? Pdf : "not a PDF"u8.ToArray());
        var result = await new PdfUploader(Folders, UnexpectedToken, client).UploadAsync(body, default);
        Assert.Equal(HttpStatusCode.BadRequest, result.Status);
    }

    [Fact]
    public async Task RejectsPathOverrideAndOversizedPdf()
    {
        using var client = new HttpClient();
        var uploader = new PdfUploader(Folders, UnexpectedToken, client);
        using var overrideRequest = new MemoryStream("""
            {"folder":"elektrina","filename":"faktura.pdf","path":"/Dokumenty","contentBase64":"AA=="}
            """u8.ToArray());
        using var oversized = Body(pdf: new byte[4 * 1024 * 1024 + 1]);
        Assert.Equal(HttpStatusCode.BadRequest, (await uploader.UploadAsync(overrideRequest, default)).Status);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await uploader.UploadAsync(oversized, default)).Status);
    }

    private static async Task<UploadResult> Upload(HttpClient client)
    {
        using var body = Body();
        return await new PdfUploader(Folders, _ => Task.FromResult("example-token"), client).UploadAsync(body, default);
    }

    private static Task<string> UnexpectedToken(CancellationToken _) =>
        throw new InvalidOperationException("Invalid input must not request credentials");

    private static MemoryStream Body(string folder = "elektrina", string filename = "faktura 1.pdf", byte[]? pdf = null) =>
        new(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            folder, filename, contentBase64 = Convert.ToBase64String(pdf ?? Pdf)
        })));

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
