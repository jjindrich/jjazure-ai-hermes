using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
{
    Timeout = TimeSpan.FromSeconds(20)
};

if (args is ["setup", .. var setupArgs])
    return await OneDriveSetup.RunAsync(setupArgs, http);

UploaderProvider? local = null;
if (args is ["local", .. var localArgs])
{
    local = await OneDriveSetup.ConnectLocalAsync(localArgs, http);
    if (local is null) return 1;
    args = [];
}

var builder = WebApplication.CreateSlimBuilder(args);
builder.Services.AddSingleton(http);
if (local is null)
{
    builder.Services.AddSingleton<UploaderProvider>();
}
else
{
    builder.Services.AddSingleton(local);
    builder.WebHost.UseUrls("http://127.0.0.1:5080");
}
builder.Services.AddSingleton<UploadPdf>();
builder.Services.AddMcpServer(options =>
    {
        options.ServerInfo = new() { Name = "jjai-pdf-upload", Version = "2.0.0" };
        options.ServerInstructions = PdfTools.Instructions;
    })
    .WithHttpTransport(options => options.Stateless = true)
    .WithTools<PdfTools>();

await using var app = builder.Build();
app.MapGet("/healthz", () => Results.NoContent());
app.MapPost("/api/uploadPdf", (HttpRequest request, UploadPdf upload, CancellationToken cancellation) =>
    upload.RunAsync(request, cancellation));
app.MapPost("/api/appendElectricityExcel", (HttpRequest request, UploadPdf upload, CancellationToken cancellation) =>
    upload.RunAppendExcelAsync(request, cancellation));
// Every MCP request (initialize, tools/list, tools/call) needs the same key as the REST route.
app.UseWhen(context => context.Request.Path.StartsWithSegments("/mcp"), mcp => mcp.Use(async (context, next) =>
{
    if (context.RequestServices.GetRequiredService<UploadPdf>().Authenticate(context.Request) is { } rejected)
    {
        await UploadPdf.Respond(rejected).ExecuteAsync(context);
        return;
    }
    await next(context);
}));
app.MapMcp("/mcp");
await app.RunAsync();
return 0;
