using System.Text.Json;
using JJai.EmailTrigger;

if (args.Length > 0 && args[0] != "serve" && !args[0].StartsWith('-'))
{
    var options = TriggerOptions.FromEnvironment();
    switch (args[0])
    {
        case "sync-config":
            if (args.Length < 4)
            {
                Console.Error.WriteLine("Usage: jjai-email-trigger sync-config <configPath> <mcpConfigPath> <workspacePath>");
                return 2;
            }
            return ConfigSyncCommand.Run(args[1], args[2], args[3]);

        case "workspace-create-pdf":
        {
            using var doc = ReadStdinJson();
            Console.WriteLine(WorkspaceCommands.CreatePdf(options, doc.RootElement));
            return 0;
        }

        case "workspace-list-files":
            Console.WriteLine(WorkspaceCommands.ListFiles(options));
            return 0;

        case "workspace-prepare-upload":
        {
            using var doc = ReadStdinJson();
            Console.WriteLine(WorkspaceCommands.PrepareUpload(options, doc.RootElement));
            return 0;
        }

        case "workspace-validate-excel":
        {
            using var doc = ReadStdinJson();
            Console.WriteLine(WorkspaceCommands.ValidateExcel(doc.RootElement));
            return 0;
        }

        case "probe-mcp":
            if (args.Length < 3)
            {
                Console.Error.WriteLine("Usage: jjai-email-trigger probe-mcp <mcpConfigPath> <connectorName> [...]");
                return 2;
            }
            return await WorkspaceCommands.ProbeMcpAsync(args[1], args[2..]);

        default:
            Console.Error.WriteLine($"Unknown command: {args[0]}");
            return 2;
    }
}

var triggerOptions = TriggerOptions.FromEnvironment();
var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o =>
{
    o.SingleLine = true;
    o.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
});
builder.WebHost.UseUrls(triggerOptions.ListenUrl);
builder.Services.AddSingleton(triggerOptions);
builder.Services.AddSingleton<IWebUiNotifier, HermesWebUiNotifier>();
builder.Services.AddSingleton<EmailProcessor>();

var app = builder.Build();
app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "jjai-email-trigger" }));
app.MapPost("/trigger", HandleTriggerAsync);
app.MapPost("/", HandleTriggerAsync);
await app.RunAsync();
return 0;

static async Task<IResult> HandleTriggerAsync(
    HttpRequest request,
    EmailProcessor processor,
    TriggerOptions options,
    ILogger<EmailProcessor> logger)
{
    JsonDocument doc;
    try
    {
        doc = await JsonDocument.ParseAsync(request.Body);
    }
    catch (JsonException)
    {
        return Results.Json(new { status = "error", error = "invalid_json" }, statusCode: 400);
    }

    using (doc)
    {
        var messages = EmailPayloadParser.ExtractMessages(doc.RootElement);
        if (messages.Count == 0)
            return Results.Ok(new { status = "ok", accepted = 0 });

        var (pending, duplicates) = processor.ClaimPending(messages);
        logger.LogInformation("Trigger received {Total} message(s): {Queued} queued, {Duplicates} duplicate(s)",
            messages.Count, pending.Count, duplicates);

        if (pending.Count == 0)
            return Results.Ok(new { status = "ok", accepted = 0, duplicates });

        if (options.TriggerSync)
        {
            var results = await processor.ProcessBatchAsync(pending);
            return Results.Ok(new { status = "ok", accepted = pending.Count, results });
        }

        _ = Task.Run(() => processor.ProcessBatchAsync(pending));
        return Results.Json(new { status = "accepted", accepted = pending.Count, duplicates }, statusCode: 202);
    }
}

static JsonDocument ReadStdinJson()
{
    var raw = Console.In.ReadToEnd();
    return string.IsNullOrWhiteSpace(raw)
        ? JsonDocument.Parse("{}")
        : JsonDocument.Parse(raw);
}

public partial class Program;
