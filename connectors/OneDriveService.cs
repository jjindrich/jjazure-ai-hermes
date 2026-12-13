using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Azure;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;

public sealed class OneDriveClientProvider
{
    private readonly Lazy<OneDriveClient> client;

    public OneDriveClientProvider(HttpClient http) : this(() => FromEnvironment(http)) { }

    internal OneDriveClientProvider(Func<OneDriveClient> create) => client = new(create);

    internal OneDriveClient GetClient() => client.Value;

    private static OneDriveClient FromEnvironment(HttpClient http)
    {
        var credential = new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(Setting("AZURE_CLIENT_ID")));
        var vault = new SecretClient(new Uri(Setting("KEY_VAULT_URL")), credential);
        var tokens = new OneDriveTokenSource(http, Setting("ONEDRIVE_CLIENT_ID"), new KeyVaultRefreshTokenStore(vault));
        return new OneDriveClient(tokens.GetTokenAsync, http);
    }

    private static string Setting(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value : throw new InvalidOperationException($"Missing {name}");
}

public sealed class OneDriveService(
    OneDriveClientProvider provider,
    IConfiguration configuration,
    ILogger<OneDriveService> logger)
{
    internal OneDriveResult? Authenticate(HttpRequest request)
    {
        var key = configuration["PDF_UPLOAD_API_KEY"];
        if (key is not { Length: 64 } || !key.All(char.IsAsciiHexDigit))
        {
            logger.LogError("OneDrive connector API key is missing or is not a 32-byte hex key");
            return OneDriveResult.Error(HttpStatusCode.ServiceUnavailable, "onedrive_not_configured");
        }

        var failure = !request.Headers.TryGetValue("X-JJai-Upload-Key", out var header) ? "missing_header"
            : header.Count != 1 ? "multiple_values"
            : header[0] is not { Length: 64 } supplied ? "invalid_length"
            : !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), Encoding.ASCII.GetBytes(key))
                ? "value_mismatch"
                : null;
        if (failure is null) return null;
        logger.LogInformation("OneDrive connector authentication rejected: {Reason}", failure);
        return OneDriveResult.Error(HttpStatusCode.Unauthorized, "invalid_api_key");
    }

    internal Task<OneDriveResult> ExecuteAsync(
        string operation,
        Func<OneDriveClient, Task<OneDriveResult>> action,
        CancellationToken cancellation) => RunCoreAsync(operation, action, cancellation);

    private async Task<OneDriveResult> RunCoreAsync(
        string operation,
        Func<OneDriveClient, Task<OneDriveResult>> action,
        CancellationToken cancellation)
    {
        if (TryGetClient() is not { } client)
            return OneDriveResult.Error(HttpStatusCode.ServiceUnavailable, "onedrive_not_configured");

        OneDriveResult result;
        try
        {
            result = await action(client);
        }
        catch (Exception e) when (e is HttpRequestException or RequestFailedException or OAuthException or
            JsonException or InvalidOperationException or AuthenticationFailedException ||
            (e is OperationCanceledException && !cancellation.IsCancellationRequested))
        {
            logger.LogError("OneDrive {Operation} could not be confirmed ({Type}: {Message})",
                operation, e.GetType().Name, e.Message);
            result = OneDriveResult.Error(HttpStatusCode.BadGateway, "onedrive_unavailable");
        }

        if (result.UpstreamStatus is { } upstream)
            logger.LogError("OneDrive {Operation} failed: HTTP {Status} {Detail}",
                operation, (int)upstream, result.UpstreamDetail);
        return result;
    }

    private OneDriveClient? TryGetClient()
    {
        try
        {
            return provider.GetClient();
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or FormatException)
        {
            logger.LogError("OneDrive connector is not configured ({Type})", e.GetType().Name);
            return null;
        }
    }

    internal static IResult Respond(OneDriveResult result) =>
        Results.Json(result.Body, statusCode: (int)result.Status);
}
