using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

public sealed class UploadPdfTests
{
    private static readonly string Key = new('a', 64);

    [Theory]
    [InlineData("missing_header")]
    [InlineData("multiple_values")]
    [InlineData("invalid_length")]
    [InlineData("value_mismatch")]
    public async Task RejectsInvalidKeysBeforeReadingTheBodyAndLogsOnlyTheReason(string reason)
    {
        using var client = new HttpClient();
        var logger = new UploadLogger();
        var endpoint = Endpoint(client, Key, logger);
        using var unreadable = new MemoryStream();
        unreadable.Dispose();

        var credentials = reason switch
        {
            "missing_header" => Array.Empty<string>(),
            "multiple_values" => [Key, Key],
            "invalid_length" => ["malformed-key"],
            "value_mismatch" => [new string('b', 64)],
            _ => throw new ArgumentOutOfRangeException(nameof(reason))
        };
        var request = new DefaultHttpContext().Request;
        request.Body = unreadable;
        if (credentials.Length > 0) request.Headers["X-JJai-Upload-Key"] = credentials;

        var result = await endpoint.RunAsync(request, default);

        Assert.Equal(StatusCodes.Status401Unauthorized, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        var response = JsonSerializer.Serialize(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
        Assert.Contains("invalid_api_key", response);
        Assert.DoesNotContain(reason, response);
        var message = Assert.Single(logger.Messages);
        Assert.EndsWith(reason, message);
        Assert.DoesNotContain(Key, message);
        foreach (var credential in credentials) Assert.DoesNotContain(credential, message);
    }

    [Fact]
    public async Task FailsClosedWhenNoKeyIsConfigured()
    {
        using var client = new HttpClient();
        var endpoint = Endpoint(client, null);
        var request = new DefaultHttpContext().Request;

        var result = await endpoint.RunAsync(request, default);

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
    }

    private static UploadPdf Endpoint(HttpClient client, string? key, ILogger<UploadPdf>? logger = null) =>
        new(new UploaderProvider(client),
            new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["PDF_UPLOAD_API_KEY"] = key }).Build(),
            logger ?? NullLogger<UploadPdf>.Instance);

    private sealed class UploadLogger : ILogger<UploadPdf>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
