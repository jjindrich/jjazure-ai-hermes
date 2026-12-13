using System.ComponentModel;
using System.Net;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;

[McpServerToolType]
public sealed class PdfTools(UploadPdf upload)
{
    internal const string Instructions =
        "Saves new PDF files and appends electricity invoice rows into Excel workbooks inside explicitly approved " +
        "folders of the owner's personal OneDrive. Existing PDF files are never overwritten; Excel workbooks are " +
        "created if missing or appended row-by-row while preserving existing rows. After a successful save, " +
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

    [McpServerTool(Name = "append_electricity_excel", Title = "Append electricity invoice to OneDrive Excel",
        ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true, UseStructuredContent = false)]
    [Description("Appends one extracted electricity invoice row (billing period, amount in CZK, electricity consumption in kWh) " +
        "to an Excel (.xlsx) workbook in an approved OneDrive folder. Creates the workbook with Czech headers if it does not exist, " +
        "preserves existing rows if it does, and skips duplicate invoice rows. Returns folder, filename, created, alreadyRecorded, rowNumber, totalRows, uploadedBy, signed and webUrl.")]
    public async Task<string> AppendElectricityExcelAsync(
        [Description("Approved folder alias returned by list_pdf_folders, for example \"elektrina\".")] string folder,
        [Description("Billing time period from the invoice, e.g. \"01.11.2026 – 30.11.2026\".")] string period,
        [Description("Total invoice amount in CZK as a number, e.g. 4900.80.")] decimal amount,
        [Description("Total electricity consumption in kWh as a number (convert MWh to kWh: 1 MWh = 1000 kWh), e.g. 1232.")] decimal consumptionKwh,
        [Description("Excel file name ending in .xlsx (default \"faktury-elektrina.xlsx\").")] string? filename = null,
        [Description("Optional electricity supplier name, e.g. \"Pražská plynárenská, a.s.\".")] string? supplier = null,
        [Description("Optional invoice / variable symbol number, e.g. \"1126560220\".")] string? invoiceNumber = null,
        [Description("Optional payment due date, e.g. \"29.12.2026\".")] string? dueDate = null,
        [Description("Optional archived PDF filename on OneDrive.")] string? pdfFilename = null,
        CancellationToken cancellationToken = default)
    {
        var payload = new
        {
            folder,
            filename = string.IsNullOrWhiteSpace(filename) ? ExcelAppender.DefaultFilename : filename.Trim(),
            period,
            amount,
            consumptionKwh,
            supplier = supplier ?? "",
            invoiceNumber = invoiceNumber ?? "",
            dueDate = dueDate ?? "",
            pdfFilename = pdfFilename ?? ""
        };
        using var body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(payload));
        var result = await upload.ExecuteAppendExcelAsync(body, cancellationToken);
        var json = JsonSerializer.Serialize(result.Body);
        return result.Status is HttpStatusCode.OK or HttpStatusCode.Created
            ? json
            : throw new McpException($"append_electricity_excel failed with HTTP {(int)result.Status}: {json}");
    }

    [McpServerTool(Name = "list_pdf_folders", Title = "List approved OneDrive folders", ReadOnly = true,
        Idempotent = true, OpenWorld = false, UseStructuredContent = false)]
    [Description("Lists the aliases of the OneDrive folders where upload_pdf and append_electricity_excel may save files.")]
    public string ListPdfFolders() => upload.FolderAliases() is { } aliases
        ? JsonSerializer.Serialize(aliases)
        : throw new McpException("upload_not_configured");
}
