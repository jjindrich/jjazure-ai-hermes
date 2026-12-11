using System.ComponentModel;
using System.Net;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;

[McpServerToolType]
public sealed class PdfTools(UploadPdf upload)
{
    internal const string Instructions =
        "Saves new PDF files into explicitly approved folders of the owner's personal OneDrive. " +
        "Existing files are never overwritten and nothing can be read or deleted. After a successful save, " +
        "tell the user that JJai saved the file, include the returned link and sign the message as JJai.";

    [McpServerTool(Name = "upload_pdf", Title = "Save PDF to OneDrive", ReadOnly = false, Destructive = false,
        Idempotent = false, OpenWorld = true, UseStructuredContent = false)]
    [Description("Saves a new PDF into an approved folder of the owner's personal OneDrive. " +
        "Fails with file_already_exists instead of overwriting. Returns folder, filename, uploadedBy, signed and webUrl.")]
    public async Task<string> UploadPdfAsync(
        [Description("Approved folder alias returned by list_pdf_folders, for example \"elektrina\".")] string folder,
        [Description("New file name ending in .pdf, without any folder path.")] string filename,
        [Description("The whole PDF as standard base64 without line breaks; at most 4 MiB after decoding.")] string contentBase64,
        CancellationToken cancellationToken)
    {
        using var body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new { folder, filename, contentBase64 }));
        var result = await upload.ExecuteAsync(body, cancellationToken);
        var json = JsonSerializer.Serialize(result.Body);
        return result.Status == HttpStatusCode.Created
            ? json
            : throw new McpException($"upload_pdf failed with HTTP {(int)result.Status}: {json}");
    }

    [McpServerTool(Name = "list_pdf_folders", Title = "List approved OneDrive folders", ReadOnly = true,
        Idempotent = true, OpenWorld = false, UseStructuredContent = false)]
    [Description("Lists the aliases of the OneDrive folders where upload_pdf may save files.")]
    public string ListPdfFolders() => upload.FolderAliases() is { } aliases
        ? JsonSerializer.Serialize(aliases)
        : throw new McpException("upload_not_configured");
}
