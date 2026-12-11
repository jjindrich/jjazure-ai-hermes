using System.Net;
using System.Net.Http.Json;
using Xunit;

public sealed class OneDriveTokenSourceTests
{
    [Fact]
    public async Task RotatesRefreshTokenIntoStoreAndCachesAccessToken()
    {
        var calls = 0;
        using var client = new HttpClient(new Handler(async (request, cancellation) =>
        {
            calls++;
            Assert.Equal("https://login.microsoftonline.com/consumers/oauth2/v2.0/token", request.RequestUri!.AbsoluteUri);
            var form = await request.Content!.ReadAsStringAsync(cancellation);
            Assert.Contains("refresh_token=initial-refresh", form);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { access_token = "access-1", expires_in = 3600, refresh_token = "rotated-refresh" })
            };
        }));
        var store = new MemoryRefreshTokenStore("initial-refresh");
        var tokens = new OneDriveTokenSource(client, "00000000-0000-0000-0000-000000000000", store);

        Assert.Equal("access-1", await tokens.GetTokenAsync(default));
        Assert.Equal("access-1", await tokens.GetTokenAsync(default));

        Assert.Equal(1, calls);
        Assert.Equal("rotated-refresh", await store.ReadAsync(default));
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
