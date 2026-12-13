using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Security.KeyVault.Secrets;

internal sealed class OAuthException(string code, int? aadsts = null)
    : Exception(aadsts is null ? $"Microsoft OAuth: {code}" : $"Microsoft OAuth: {code} (AADSTS{aadsts})")
{
    public string Code { get; } = code;
}

internal static class OneDriveOAuth
{
    internal const string Scope = "https://graph.microsoft.com/Files.ReadWrite offline_access";
    internal const string RefreshSecret = "onedrive-refresh-token";
    private const string Authority = "https://login.microsoftonline.com/consumers/oauth2/v2.0";

    internal static async Task<JsonElement> RequestAsync(HttpClient http, string endpoint,
        Dictionary<string, string> fields, CancellationToken cancellation)
    {
        using var body = new FormUrlEncodedContent(fields);
        using var response = await http.PostAsync($"{Authority}/{endpoint}", body, cancellation);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(cancellation);
        if (!response.IsSuccessStatusCode)
        {
            var code = OneDriveClient.ReadString(result, "error");
            // error_codes holds numeric AADSTS codes only, so it is safe to log for diagnosis.
            int? aadsts = result.ValueKind == JsonValueKind.Object &&
                result.TryGetProperty("error_codes", out var codes) && codes.ValueKind == JsonValueKind.Array &&
                codes.GetArrayLength() > 0 && codes[0].ValueKind == JsonValueKind.Number &&
                codes[0].TryGetInt32(out var first) ? first : null;
            throw new OAuthException(code is { Length: > 0 and <= 64 } &&
                code.All(c => c is >= 'a' and <= 'z' or '_') ? code : "unknown_error", aadsts);
        }
        return result;
    }

    internal static int Seconds(JsonElement value, string name)
    {
        if (value.TryGetProperty(name, out var field) &&
            (field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out var seconds) ||
             field.ValueKind == JsonValueKind.String &&
             int.TryParse(field.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out seconds)) &&
            seconds > 0)
            return seconds;
        throw new InvalidOperationException($"Microsoft OAuth did not return a valid {name}");
    }

    internal static string Require(JsonElement value, string name) =>
        OneDriveClient.ReadString(value, name) is { Length: > 0 } text
            ? text : throw new InvalidOperationException($"Microsoft OAuth did not return {name}");
}

internal interface IRefreshTokenStore
{
    Task<string> ReadAsync(CancellationToken cancellation);
    Task WriteAsync(string refreshToken, CancellationToken cancellation);
}

internal sealed class KeyVaultRefreshTokenStore(SecretClient vault) : IRefreshTokenStore
{
    public async Task<string> ReadAsync(CancellationToken cancellation) =>
        (await vault.GetSecretAsync(OneDriveOAuth.RefreshSecret, cancellationToken: cancellation)).Value.Value;

    public Task WriteAsync(string refreshToken, CancellationToken cancellation) =>
        vault.SetSecretAsync(OneDriveOAuth.RefreshSecret, refreshToken, cancellation);
}

// Local runs keep the refresh token only in process memory; it is never written to disk or Key Vault.
internal sealed class MemoryRefreshTokenStore(string refreshToken) : IRefreshTokenStore
{
    private string current = refreshToken;

    public Task<string> ReadAsync(CancellationToken cancellation) => Task.FromResult(Volatile.Read(ref current));

    public Task WriteAsync(string refreshToken, CancellationToken cancellation)
    {
        Volatile.Write(ref current, refreshToken);
        return Task.CompletedTask;
    }
}

internal sealed class OneDriveTokenSource(HttpClient http, string clientId, IRefreshTokenStore store)
{
    private readonly SemaphoreSlim refreshLock = new(1);
    private string? accessToken;
    private DateTimeOffset expiresAt;

    internal async Task<string> GetTokenAsync(CancellationToken cancellation)
    {
        await refreshLock.WaitAsync(cancellation);
        try
        {
            if (accessToken is not null && expiresAt > DateTimeOffset.UtcNow) return accessToken;
            var secret = await store.ReadAsync(cancellation);
            var result = await OneDriveOAuth.RequestAsync(http, "token", new()
            {
                ["client_id"] = clientId,
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = secret,
                ["scope"] = OneDriveOAuth.Scope
            }, cancellation);
            var token = OneDriveOAuth.Require(result, "access_token");
            var lifetime = OneDriveOAuth.Seconds(result, "expires_in");
            if (OneDriveClient.ReadString(result, "refresh_token") is { Length: > 0 } next && next != secret)
                await store.WriteAsync(next, cancellation);

            expiresAt = DateTimeOffset.UtcNow.AddSeconds(lifetime - 60);
            return accessToken = token;
        }
        finally
        {
            refreshLock.Release();
        }
    }
}
