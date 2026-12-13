using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
{
    Timeout = TimeSpan.FromSeconds(20)
};

if (args is ["setup", .. var setupArgs])
    return await OneDriveSetup.RunAsync(setupArgs, http);

OneDriveClientProvider? local = null;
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
    builder.Services.AddSingleton<OneDriveClientProvider>();
}
else
{
    builder.Services.AddSingleton(local);
    builder.WebHost.UseUrls("http://127.0.0.1:5080");
}
builder.Services.AddSingleton<OneDriveService>();
builder.Services.AddMcpServer(options =>
    {
        options.ServerInfo = new() { Name = "jjai-onedrive", Version = "3.0.0" };
        options.ServerInstructions = OneDriveTools.Instructions;
    })
    .WithHttpTransport(options => options.Stateless = true)
    .WithTools<OneDriveTools>();

await using var app = builder.Build();
app.MapGet("/healthz", () => Results.NoContent());
// Every MCP request (initialize, tools/list, tools/call) requires the configured connector API key.
app.UseWhen(context => context.Request.Path.StartsWithSegments("/mcp"), mcp => mcp.Use(async (context, next) =>
{
    if (context.RequestServices.GetRequiredService<OneDriveService>().Authenticate(context.Request) is { } rejected)
    {
        await OneDriveService.Respond(rejected).ExecuteAsync(context);
        return;
    }
    await next(context);
}));
app.MapMcp("/mcp");
await app.RunAsync();
return 0;
