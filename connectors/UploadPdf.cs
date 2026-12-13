using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Azure;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;

public sealed class UploaderProvider
{
    private readonly Lazy<PdfUploader> uploader;

    public UploaderProvider(HttpClient http) : this(() => FromEnvironment(http)) { }

    internal UploaderProvider(Func<PdfUploader> create) => uploader = new(create);

    internal PdfUploader GetUploader() => uploader.Value;

    private static PdfUploader FromEnvironment(HttpClient http)
    {
        var folders = PdfUploader.ParseFolders(Setting("PDF_UPLOAD_FOLDERS"));
        var credential = new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(Setting("AZURE_CLIENT_ID")));
        var vault = new SecretClient(new Uri(Setting("KEY_VAULT_URL")), credential);
        var tokens = new OneDriveTokenSource(http, Setting("ONEDRIVE_CLIENT_ID"), new KeyVaultRefreshTokenStore(vault));
        return new PdfUploader(folders, tokens.GetTokenAsync, http);
    }

    private static string Setting(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value : throw new InvalidOperationException($"Missing {name}");
}

public sealed class UploadPdf(UploaderProvider provider, IConfiguration configuration, ILogger<UploadPdf> logger)
{
    public async Task<IResult> RunAsync(HttpRequest request, CancellationToken cancellation) =>
        Respond(Authenticate(request) ?? await ExecuteAsync(request.Body, cancellation));

    public async Task<IResult> RunAppendExcelAsync(HttpRequest request, CancellationToken cancellation) =>
        Respond(Authenticate(request) ?? await ExecuteAppendExcelAsync(request.Body, cancellation));

    // Returns the rejection to send, or null when the request carries the configured key.
    internal UploadResult? Authenticate(HttpRequest request)
    {
        var key = configuration["PDF_UPLOAD_API_KEY"];
        if (key is not { Length: 64 } || !key.All(char.IsAsciiHexDigit))
        {
            logger.LogError("PDF upload API key is missing or is not a 32-byte hex key");
            return UploadResult.Error(HttpStatusCode.ServiceUnavailable, "upload_not_configured");
        }

        var failure = !request.Headers.TryGetValue("X-JJai-Upload-Key", out var header) ? "missing_header"
            : header.Count != 1 ? "multiple_values"
            : header[0] is not { Length: 64 } supplied ? "invalid_length"
            : !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), Encoding.ASCII.GetBytes(key))
                ? "value_mismatch"
                : null;
        if (failure is null) return null;
        logger.LogInformation("PDF upload authentication rejected: {Reason}", failure);
        return UploadResult.Error(HttpStatusCode.Unauthorized, "invalid_api_key");
    }

    internal async Task<UploadResult> ExecuteAsync(Stream body, CancellationToken cancellation)
    {
        if (GetUploader() is not { } uploader)
            return UploadResult.Error(HttpStatusCode.ServiceUnavailable, "upload_not_configured");

        UploadResult result;
        try
        {
            result = await uploader.UploadAsync(body, cancellation);
        }
        catch (Exception e) when (e is HttpRequestException or RequestFailedException or OAuthException or
            JsonException or InvalidOperationException or AuthenticationFailedException ||
            (e is OperationCanceledException && !cancellation.IsCancellationRequested))
        {
            logger.LogError("OneDrive PDF upload could not be confirmed ({Type}: {Message})", e.GetType().Name, e.Message);
            result = UploadResult.Error(HttpStatusCode.BadGateway, "onedrive_unavailable");
        }
        if (result.UpstreamStatus is { } upstream)
            logger.LogError("OneDrive PDF upload failed: HTTP {Status} {Detail}", (int)upstream, result.UpstreamDetail);
        return result;
    }

    internal async Task<UploadResult> ExecuteAppendExcelAsync(Stream body, CancellationToken cancellation)
    {
        if (GetUploader() is not { } uploader)
            return UploadResult.Error(HttpStatusCode.ServiceUnavailable, "upload_not_configured");

        UploadResult result;
        try
        {
            result = await new ExcelAppender(uploader).AppendAsync(body, cancellation);
        }
        catch (Exception e) when (e is HttpRequestException or RequestFailedException or OAuthException or
            JsonException or InvalidOperationException or AuthenticationFailedException ||
            (e is OperationCanceledException && !cancellation.IsCancellationRequested))
        {
            logger.LogError("OneDrive Excel append could not be confirmed ({Type}: {Message})", e.GetType().Name, e.Message);
            result = UploadResult.Error(HttpStatusCode.BadGateway, "onedrive_unavailable");
        }
        if (result.UpstreamStatus is { } upstream)
            logger.LogError("OneDrive Excel append failed: HTTP {Status} {Detail}", (int)upstream, result.UpstreamDetail);
        return result;
    }

    internal IReadOnlyCollection<string>? FolderAliases() => GetUploader()?.FolderAliases;

    private PdfUploader? GetUploader()
    {
        try
        {
            return provider.GetUploader();
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or
            FormatException or JsonException)
        {
            logger.LogError("OneDrive PDF upload is not configured ({Type})", e.GetType().Name);
            return null;
        }
    }

    internal static IResult Respond(UploadResult result) => Results.Json(result.Body, statusCode: (int)result.Status);
}
