using System.ComponentModel;
using System.Net;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;

[McpServerToolType]
public sealed class OneDriveTools(OneDriveService service)
{
    internal const string Instructions =
        "General personal OneDrive MCP connector (non-destructive: list, create folder, download, upload, search). " +
        "Works with any folder path and any file type up to 4 MiB. Existing files are never overwritten unless " +
        "overwrite=true is explicitly passed. After saving or updating a file on OneDrive, tell the user that JJai " +
        "performed the action, include the returned webUrl and sign the message as JJai.";

    [McpServerTool(Name = "onedrive_list_items", Title = "List OneDrive folder contents",
        ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true, UseStructuredContent = false)]
    [Description("Lists folders and files in the root or any subfolder of the owner's personal OneDrive. " +
        "Pass an empty string or omit path to list the root folder.")]
    public Task<string> ListItemsAsync(
        [Description("Folder path relative to OneDrive root, e.g. \"\" for root, \"Elektřina\", or \"Dokumenty/Výlety\".")] string? path = null,
        [Description("Maximum items to return (1-200, default 50).")] int? top = null,
        CancellationToken cancellationToken = default) =>
        InvokeAsync("list_items", c => c.ListItemsAsync(path, top, cancellationToken), cancellationToken);

    [McpServerTool(Name = "onedrive_create_folder", Title = "Create OneDrive folder",
        ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true, UseStructuredContent = false)]
    [Description("Creates a folder (including any missing parent folders) in the owner's personal OneDrive. " +
        "Idempotent if the folder already exists.")]
    public Task<string> CreateFolderAsync(
        [Description("Folder path relative to OneDrive root, e.g. \"Výlety/2026\" or \"Elektřina\".")] string path,
        CancellationToken cancellationToken = default) =>
        InvokeAsync("create_folder", c => c.CreateFolderAsync(path, cancellationToken), cancellationToken);

    [McpServerTool(Name = "onedrive_download_file", Title = "Download file from OneDrive",
        ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true, UseStructuredContent = false)]
    [Description("Downloads any file (up to 4 MiB) from the owner's personal OneDrive. " +
        "Use encoding=\"utf8\" for text/markdown/CSV/JSON files, or encoding=\"base64\" (default) for binary files such as PDF or Excel.")]
    public Task<string> DownloadFileAsync(
        [Description("File path relative to OneDrive root, e.g. \"Elektřina/faktury-elektrina.xlsx\" or \"Poznámky/plan.md\".")] string path,
        [Description("Return encoding: \"base64\" (default, lossless for any file) or \"utf8\" (for plain text files).")] string? encoding = null,
        CancellationToken cancellationToken = default) =>
        InvokeAsync("download_file", c => c.DownloadFileAsync(path, encoding, cancellationToken), cancellationToken);

    [McpServerTool(Name = "onedrive_upload_file", Title = "Upload file to OneDrive",
        ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true, UseStructuredContent = false)]
    [Description("Uploads any file (up to 4 MiB) to any folder path in the owner's personal OneDrive (missing parent folders are created automatically). " +
        "Supply either contentBase64 (binary/any file) or contentText (UTF-8 text file). " +
        "Fails with file_already_exists unless overwrite=true is explicitly set. Signs the file description as JJai.")]
    public Task<string> UploadFileAsync(
        [Description("Target file path relative to OneDrive root, e.g. \"Elektřina/faktura-2026-11.pdf\" or \"Výlety/plan.md\".")] string path,
        [Description("Standard base64 file content without whitespace (at most 4 MiB decoded). Mutually exclusive with contentText.")] string? contentBase64 = null,
        [Description("UTF-8 text file content (convenience for .md, .txt, .csv, .json). Mutually exclusive with contentBase64.")] string? contentText = null,
        [Description("When false (default), fails with file_already_exists if a file already exists at path. Set true to replace an existing file.")] bool overwrite = false,
        [Description("Optional MIME Content-Type (inferred from file extension when omitted).")] string? contentType = null,
        CancellationToken cancellationToken = default) =>
        InvokeAsync("upload_file",
            c => c.UploadFileAsync(path, contentBase64, contentText, overwrite, contentType, cancellationToken),
            cancellationToken);

    [McpServerTool(Name = "onedrive_search_files", Title = "Search files on OneDrive",
        ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true, UseStructuredContent = false)]
    [Description("Searches files and folders across the owner's personal OneDrive by name or content query.")]
    public Task<string> SearchFilesAsync(
        [Description("Search query text, e.g. \"faktura\" or \"elektřina\".")] string query,
        [Description("Maximum results to return (1-100, default 25).")] int? top = null,
        CancellationToken cancellationToken = default) =>
        InvokeAsync("search_files", c => c.SearchFilesAsync(query, top, cancellationToken), cancellationToken);

    private async Task<string> InvokeAsync(
        string operation,
        Func<OneDriveClient, Task<OneDriveResult>> action,
        CancellationToken cancellation)
    {
        var result = await service.ExecuteAsync(operation, action, cancellation);
        var json = JsonSerializer.Serialize(result.Body);
        return result.Status is HttpStatusCode.OK or HttpStatusCode.Created
            ? json
            : throw new McpException($"onedrive_{operation} failed with HTTP {(int)result.Status}: {json}");
    }
}
