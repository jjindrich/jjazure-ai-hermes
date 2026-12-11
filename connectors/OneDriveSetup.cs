using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Core;
using Azure.Identity;

internal static class OneDriveSetup
{
    private const string Usage =
        @"Usage: dotnet .\bin\Debug\net10.0\JJai.PdfUpload.dll setup <personal-OAuth-client-id> <vault-ARM-id>" + "\n" +
        @"       dotnet .\bin\Debug\net10.0\JJai.PdfUpload.dll local <personal-OAuth-client-id>";

    internal static async Task<int> RunAsync(string[] args, HttpClient http)
    {
        if (args is not [var clientId, var vaultId] || !Guid.TryParseExact(clientId, "D", out _) ||
            !Regex.IsMatch(vaultId,
                @"\A/subscriptions/[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}/resourceGroups/[a-z0-9._()-]{1,90}/providers/Microsoft\.KeyVault/vaults/[a-z0-9-]{3,24}\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            Console.Error.WriteLine(Usage);
            return 1;
        }

        return await WithCancelKeyAsync(async cancellation =>
        {
            var (refreshToken, folders) = await ConnectAsync(clientId, http, cancellation);
            var arm = await new AzureCliCredential().GetTokenAsync(
                new TokenRequestContext(["https://management.azure.com/.default"]), cancellation);
            using var write = new HttpRequestMessage(HttpMethod.Put,
                $"https://management.azure.com{vaultId}/secrets/{OneDriveOAuth.RefreshSecret}?api-version=2023-07-01");
            write.Headers.Authorization = new AuthenticationHeaderValue("Bearer", arm.Token);
            // ARM requires a buffered request body for Key Vault secret writes.
            write.Content = new StringContent(JsonSerializer.Serialize(new { properties = new { value = refreshToken } }),
                Encoding.UTF8, "application/json");
            using var saved = await http.SendAsync(write, cancellation);
            if (!saved.IsSuccessStatusCode)
                throw new InvalidOperationException($"Key Vault secret provisioning failed: HTTP {(int)saved.StatusCode}");
            Console.WriteLine(JsonSerializer.Serialize(folders));
            return (int?)0;
        }) ?? 1;
    }

    // Signs in with device code and returns a provider whose refresh token lives only in memory.
    internal static async Task<UploaderProvider?> ConnectLocalAsync(string[] args, HttpClient http)
    {
        if (args is not [var clientId] || !Guid.TryParseExact(clientId, "D", out _))
        {
            Console.Error.WriteLine(Usage);
            return null;
        }

        return await WithCancelKeyAsync(async cancellation =>
        {
            var (refreshToken, folders) = await ConnectAsync(clientId, http, cancellation);
            Console.Error.WriteLine($"OneDrive connected; approved folders: {string.Join(", ", folders.Keys)}");
            var tokens = new OneDriveTokenSource(http, clientId, new MemoryRefreshTokenStore(refreshToken));
            return new UploaderProvider(() => new PdfUploader(folders, tokens.GetTokenAsync, http));
        });
    }

    private static async Task<T?> WithCancelKeyAsync<T>(Func<CancellationToken, Task<T>> run)
    {
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            return await run(stop.Token);
        }
        catch (Exception e) when (e is OAuthException or IOException or InvalidOperationException)
        {
            Console.Error.WriteLine(e.Message);
            return default;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or OperationCanceledException or AuthenticationFailedException)
        {
            Console.Error.WriteLine($"OneDrive setup failed ({e.GetType().Name})");
            return default;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    private static async Task<(string RefreshToken, IReadOnlyDictionary<string, string> Folders)> ConnectAsync(
        string clientId, HttpClient http, CancellationToken cancellation)
    {
        var paths = JsonSerializer.Deserialize<Dictionary<string, string>>(
            await File.ReadAllTextAsync("folders.json", cancellation));
        if (paths is null || paths.Count == 0) throw new InvalidOperationException("No configured folders");

        var account = await SignInAsync(clientId, http, cancellation);
        var accessToken = OneDriveOAuth.Require(account, "access_token");
        var refreshToken = OneDriveOAuth.Require(account, "refresh_token");
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (alias, path) in paths)
        {
            var segments = path is not null && path.StartsWith('/') ? path[1..].Split('/') : [];
            if (segments.Length == 0 || segments.Any(s => s is "" or "." or ".."))
                throw new InvalidOperationException($"Invalid folder path for {alias}");

            var encoded = string.Join('/', segments.Select(Uri.EscapeDataString));
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{PdfUploader.Graph}/me/drive/root:/{encoded}?$select=id,folder");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await http.SendAsync(request, cancellation);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Cannot resolve folder {alias}: HTTP {(int)response.StatusCode}");
            var item = await response.Content.ReadFromJsonAsync<JsonElement>(cancellation);
            if (!item.TryGetProperty("folder", out var facet) || facet.ValueKind != JsonValueKind.Object ||
                PdfUploader.ReadString(item, "id") is not { Length: > 0 } id)
                throw new InvalidOperationException($"{alias} is not an existing OneDrive folder");
            ids.Add(alias, id);
        }

        return (refreshToken, PdfUploader.ParseFolders(JsonSerializer.Serialize(ids)));
    }

    private static async Task<JsonElement> SignInAsync(string clientId, HttpClient http, CancellationToken cancellation)
    {
        var device = await OneDriveOAuth.RequestAsync(http, "devicecode", new()
        {
            ["client_id"] = clientId,
            ["scope"] = OneDriveOAuth.Scope
        }, cancellation);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(OneDriveOAuth.Seconds(device, "expires_in"));
        var interval = OneDriveOAuth.Seconds(device, "interval");
        Console.Error.WriteLine(OneDriveOAuth.Require(device, "message"));
        var code = OneDriveOAuth.Require(device, "device_code");
        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(interval), cancellation);
            if (DateTimeOffset.UtcNow >= deadline) break;
            try
            {
                return await OneDriveOAuth.RequestAsync(http, "token", new()
                {
                    ["client_id"] = clientId,
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                    ["device_code"] = code
                }, cancellation);
            }
            catch (OAuthException e) when (e.Code is "authorization_pending" or "slow_down")
            {
                if (e.Code == "slow_down") interval += 5;
            }
            catch (Exception e) when (!cancellation.IsCancellationRequested &&
                e is HttpRequestException or TaskCanceledException or JsonException)
            {
                Console.Error.WriteLine($"Sign-in polling hit a transient error ({e.GetType().Name}); retrying");
            }
        }
        throw new OAuthException("expired_token");
    }
}
