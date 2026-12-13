using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ClosedXML.Excel;

public sealed record ElectricityExcelRow(
    string Folder,
    string Filename,
    string Period,
    decimal Amount,
    decimal ConsumptionKwh,
    string Supplier = "",
    string InvoiceNumber = "",
    string DueDate = "",
    string PdfFilename = "");

public sealed class ExcelAppender(PdfUploader uploader)
{
    internal const string DefaultFilename = "faktury-elektrina.xlsx";
    internal const string SheetName = "Faktury elektřina";
    private const string ExcelMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const int MaxExcelBytes = 4 * 1024 * 1024;
    private const int MaxRequestBytes = 16 * 1024;
    private const decimal MaxMagnitude = 10_000_000m;

    internal static readonly string[] Headers =
    [
        "Časové období",
        "Částka (Kč)",
        "Spotřeba elektřiny (kWh)",
        "Dodavatel",
        "Číslo faktury",
        "Datum splatnosti",
        "PDF soubor",
        "Zpracováno",
        "Zpracoval"
    ];

    private static readonly double[] ColumnWidths = [26, 16, 24, 28, 18, 18, 30, 20, 12];

    public async Task<UploadResult> AppendAsync(Stream body, CancellationToken cancellation)
    {
        using var input = new MemoryStream();
        var chunk = new byte[4096];
        int count;
        while ((count = await body.ReadAsync(chunk, cancellation)) != 0)
        {
            if (input.Length + count > MaxRequestBytes)
                return UploadResult.Error(HttpStatusCode.RequestEntityTooLarge, "request_too_large");
            input.Write(chunk, 0, count);
        }
        if (input.Length == 0) return BadRequest("missing_body");

        JsonDocument parsed;
        try { parsed = JsonDocument.Parse(input.GetBuffer().AsMemory(0, (int)input.Length)); }
        catch (JsonException) { return BadRequest("invalid_json"); }
        using var document = parsed;
        var data = document.RootElement;
        if (data.ValueKind != JsonValueKind.Object || data.EnumerateObject().Any(p => p.Name is not (
            "folder" or "filename" or "period" or "amount" or "consumptionKwh" or
            "supplier" or "invoiceNumber" or "dueDate" or "pdfFilename")))
            return BadRequest("invalid_request");

        var folder = PdfUploader.ReadString(data, "folder");
        if (folder is null || !uploader.Folders.TryGetValue(folder, out var folderId))
            return BadRequest("unknown_folder");

        var filename = PdfUploader.ReadString(data, "filename") ?? DefaultFilename;
        if (!IsValidExcelFilename(filename))
            return BadRequest("invalid_filename");

        var period = (PdfUploader.ReadString(data, "period") ?? "").Trim();
        if (period.Length is 0 or > 120)
            return BadRequest("invalid_period");

        if (!TryReadDecimal(data, "amount", out var amount) || Math.Abs(amount) > MaxMagnitude)
            return BadRequest("invalid_amount");

        if (!TryReadDecimal(data, "consumptionKwh", out var consumptionKwh) || consumptionKwh < 0m || consumptionKwh > MaxMagnitude)
            return BadRequest("invalid_consumption");

        var supplier = (PdfUploader.ReadString(data, "supplier") ?? "").Trim();
        var invoiceNumber = (PdfUploader.ReadString(data, "invoiceNumber") ?? "").Trim();
        var dueDate = (PdfUploader.ReadString(data, "dueDate") ?? "").Trim();
        var pdfFilename = (PdfUploader.ReadString(data, "pdfFilename") ?? "").Trim();
        if (supplier.Length > 200 || invoiceNumber.Length > 100 || dueDate.Length > 60 || pdfFilename.Length > 160)
            return BadRequest("field_too_long");

        var row = new ElectricityExcelRow(folder, filename, period, amount, consumptionKwh,
            supplier, invoiceNumber, dueDate, pdfFilename);
        return await AppendToOneDriveAsync(folderId, row, cancellation);
    }

    private async Task<UploadResult> AppendToOneDriveAsync(
        string folderId, ElectricityExcelRow row, CancellationToken cancellation)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var token = await uploader.GetToken(cancellation);
            var existing = await FetchExistingAsync(folderId, row.Filename, token, cancellation);
            if (existing.Error is { } fetchError) return fetchError;

            byte[] workbookBytes;
            int rowNumber;
            int totalRows;
            bool alreadyRecorded;
            try
            {
                (workbookBytes, rowNumber, totalRows, alreadyRecorded) = UpdateWorkbook(existing.Bytes, row);
            }
            catch (Exception) when (existing.Exists)
            {
                return UploadResult.Error(HttpStatusCode.UnprocessableEntity, "invalid_existing_excel");
            }

            if (alreadyRecorded)
            {
                return new UploadResult(HttpStatusCode.OK, new
                {
                    folder = row.Folder,
                    filename = row.Filename,
                    created = false,
                    alreadyRecorded = true,
                    rowNumber,
                    totalRows,
                    uploadedBy = "JJai",
                    signed = true,
                    webUrl = existing.WebUrl
                });
            }

            if (workbookBytes.Length > MaxExcelBytes)
                return UploadResult.Error(HttpStatusCode.RequestEntityTooLarge, "excel_too_large");

            var conflict = existing.Exists ? "replace" : "fail";
            var putUrl = $"{PdfUploader.Graph}/me/drive/items/{Uri.EscapeDataString(folderId)}:/" +
                $"{Uri.EscapeDataString(row.Filename)}:/content?@microsoft.graph.conflictBehavior={conflict}";
            using var put = new HttpRequestMessage(HttpMethod.Put, putUrl)
            {
                Content = new ByteArrayContent(workbookBytes)
            };
            put.Content.Headers.ContentType = new MediaTypeHeaderValue(ExcelMime);
            put.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (existing.Exists && !string.IsNullOrEmpty(existing.ETag))
                put.Headers.TryAddWithoutValidation("If-Match", existing.ETag);

            using var uploaded = await uploader.Http.SendAsync(put, cancellation);
            if (attempt == 0 &&
                ((!existing.Exists && uploaded.StatusCode == HttpStatusCode.Conflict) ||
                 (existing.Exists && uploaded.StatusCode == HttpStatusCode.PreconditionFailed)))
                continue;

            if (uploaded.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created))
                return await PdfUploader.GraphErrorAsync(uploaded, cancellation);

            var (itemId, webUrl) = await PdfUploader.ReadItemAsync(uploaded, cancellation);
            var signed = itemId is not null && await uploader.SignAsync(itemId, cancellation);
            var status = existing.Exists ? HttpStatusCode.OK : HttpStatusCode.Created;
            return new UploadResult(status, new
            {
                folder = row.Folder,
                filename = row.Filename,
                created = !existing.Exists,
                alreadyRecorded = false,
                rowNumber,
                totalRows,
                uploadedBy = "JJai",
                signed,
                webUrl = webUrl ?? existing.WebUrl
            });
        }

        return UploadResult.Error(HttpStatusCode.Conflict, "excel_concurrent_modification");
    }

    private async Task<ExistingWorkbook> FetchExistingAsync(
        string folderId, string filename, string token, CancellationToken cancellation)
    {
        var metaUrl = $"{PdfUploader.Graph}/me/drive/items/{Uri.EscapeDataString(folderId)}:/" +
            $"{Uri.EscapeDataString(filename)}?$select=id,eTag,webUrl,@microsoft.graph.downloadUrl";
        using var metaReq = new HttpRequestMessage(HttpMethod.Get, metaUrl);
        metaReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var metaResp = await uploader.Http.SendAsync(metaReq, cancellation);

        if (metaResp.StatusCode == HttpStatusCode.NotFound)
            return ExistingWorkbook.Missing;
        if (!metaResp.IsSuccessStatusCode)
            return ExistingWorkbook.Failed(await PdfUploader.GraphErrorAsync(metaResp, cancellation));

        using var doc = await JsonDocument.ParseAsync(await metaResp.Content.ReadAsStreamAsync(cancellation),
            cancellationToken: cancellation);
        var root = doc.RootElement;
        var eTag = PdfUploader.ReadString(root, "eTag");
        var webUrl = Uri.TryCreate(PdfUploader.ReadString(root, "webUrl"), UriKind.Absolute, out var parsedWeb) &&
            parsedWeb.Scheme == Uri.UriSchemeHttps ? parsedWeb.AbsoluteUri : null;
        var downloadUrl = PdfUploader.ReadString(root, "@microsoft.graph.downloadUrl");

        if (downloadUrl is null)
        {
            // Fallback: request /content expecting a 302 redirect (HttpClient has AllowAutoRedirect=false).
            var contentUrl = $"{PdfUploader.Graph}/me/drive/items/{Uri.EscapeDataString(folderId)}:/" +
                $"{Uri.EscapeDataString(filename)}:/content";
            using var contentReq = new HttpRequestMessage(HttpMethod.Get, contentUrl);
            contentReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var contentResp = await uploader.Http.SendAsync(contentReq, cancellation);
            if (contentResp.StatusCode is HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect &&
                contentResp.Headers.Location is { IsAbsoluteUri: true } loc &&
                loc.Scheme == Uri.UriSchemeHttps)
            {
                downloadUrl = loc.AbsoluteUri;
            }
            else if (contentResp.IsSuccessStatusCode)
            {
                var directBytes = await ReadBoundedBytesAsync(contentResp.Content, cancellation);
                return directBytes is null
                    ? ExistingWorkbook.Failed(UploadResult.Error(HttpStatusCode.RequestEntityTooLarge, "excel_too_large"))
                    : new ExistingWorkbook(true, directBytes, eTag, webUrl, null);
            }
            else
            {
                return ExistingWorkbook.Failed(await PdfUploader.GraphErrorAsync(contentResp, cancellation));
            }
        }

        if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out var dlUri) || dlUri.Scheme != Uri.UriSchemeHttps)
            return ExistingWorkbook.Failed(UploadResult.Error(HttpStatusCode.BadGateway, "onedrive_download_failed"));

        // Pre-authenticated OneDrive download URLs must NOT receive the Graph Bearer token.
        using var dlReq = new HttpRequestMessage(HttpMethod.Get, dlUri);
        using var dlResp = await uploader.Http.SendAsync(dlReq, cancellation);
        if (!dlResp.IsSuccessStatusCode)
            return ExistingWorkbook.Failed(UploadResult.Error(HttpStatusCode.BadGateway, "onedrive_download_failed", dlResp.StatusCode));

        var bytes = await ReadBoundedBytesAsync(dlResp.Content, cancellation);
        if (bytes is null)
            return ExistingWorkbook.Failed(UploadResult.Error(HttpStatusCode.RequestEntityTooLarge, "excel_too_large"));
        return new ExistingWorkbook(true, bytes, eTag, webUrl, null);
    }

    private static async Task<byte[]?> ReadBoundedBytesAsync(HttpContent content, CancellationToken cancellation)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellation);
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellation)) != 0)
        {
            if (ms.Length + read > MaxExcelBytes) return null;
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    internal static (byte[] Bytes, int RowNumber, int TotalRows, bool AlreadyRecorded) UpdateWorkbook(
        byte[]? existingBytes, ElectricityExcelRow row)
    {
        using var workbook = existingBytes is { Length: > 0 }
            ? new XLWorkbook(new MemoryStream(existingBytes))
            : new XLWorkbook();

        var ws = workbook.Worksheets.FirstOrDefault(s =>
                     string.Equals(s.Name, SheetName, StringComparison.OrdinalIgnoreCase))
                 ?? workbook.Worksheets.FirstOrDefault()
                 ?? workbook.Worksheets.Add(SheetName);

        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 0;
        if (lastRow == 0)
        {
            for (var col = 1; col <= Headers.Length; col++)
            {
                var header = ws.Cell(1, col);
                header.Value = Headers[col - 1];
                header.Style.Font.Bold = true;
                header.Style.Fill.BackgroundColor = XLColor.FromHtml("#E4E9EF");
                header.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
                header.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                ws.Column(col).Width = ColumnWidths[col - 1];
            }
            ws.Row(1).Height = 22;
            ws.SheetView.FreezeRows(1);
            lastRow = 1;
        }

        var cleanPeriod = CleanCellText(row.Period);
        var cleanSupplier = CleanCellText(row.Supplier);
        var cleanInvoice = CleanCellText(row.InvoiceNumber);
        var cleanDueDate = CleanCellText(row.DueDate);
        var cleanPdf = CleanCellText(row.PdfFilename);

        // Deduplicate against existing data rows (2..lastRow).
        for (var r = 2; r <= lastRow; r++)
        {
            var existingPeriod = ws.Cell(r, 1).GetString().Trim();
            var existingInvoice = ws.Cell(r, 5).GetString().Trim();
            if (!string.IsNullOrEmpty(cleanInvoice) &&
                string.Equals(existingInvoice, cleanInvoice, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existingPeriod, cleanPeriod, StringComparison.OrdinalIgnoreCase))
            {
                return (existingBytes ?? [], r, Math.Max(0, lastRow - 1), true);
            }

            if (string.Equals(existingPeriod, cleanPeriod, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existingInvoice, cleanInvoice, StringComparison.OrdinalIgnoreCase) &&
                TryGetCellDecimal(ws.Cell(r, 2), out var existingAmount) && existingAmount == row.Amount &&
                TryGetCellDecimal(ws.Cell(r, 3), out var existingKwh) && existingKwh == row.ConsumptionKwh)
            {
                return (existingBytes ?? [], r, Math.Max(0, lastRow - 1), true);
            }
        }

        var nextRow = lastRow + 1;
        SetSafeText(ws.Cell(nextRow, 1), cleanPeriod);

        var amountCell = ws.Cell(nextRow, 2);
        amountCell.Value = row.Amount;
        amountCell.Style.NumberFormat.Format = "#,##0.00";

        var kwhCell = ws.Cell(nextRow, 3);
        kwhCell.Value = row.ConsumptionKwh;
        kwhCell.Style.NumberFormat.Format = "#,##0.###";

        SetSafeText(ws.Cell(nextRow, 4), cleanSupplier);

        var invCell = ws.Cell(nextRow, 5);
        invCell.Style.NumberFormat.Format = "@";
        SetSafeText(invCell, cleanInvoice);

        SetSafeText(ws.Cell(nextRow, 6), cleanDueDate);
        SetSafeText(ws.Cell(nextRow, 7), cleanPdf);
        ws.Cell(nextRow, 8).Value = FormatTimestamp();
        ws.Cell(nextRow, 9).Value = "JJai";

        // Keep any existing Excel Table or AutoFilter aligned with the newly appended row.
        var table = ws.Tables.FirstOrDefault(t => t.LastRow().RowNumber() == lastRow);
        if (table is not null)
        {
            var lastCol = Math.Max(table.ColumnCount(), Headers.Length);
            table.Resize(table.FirstCell().Address, ws.Cell(nextRow, lastCol).Address);
        }
        else if (ws.AutoFilter.IsEnabled || lastRow == 1)
        {
            ws.Range(1, 1, nextRow, Headers.Length).SetAutoFilter();
        }

        workbook.Properties.Author = string.IsNullOrWhiteSpace(workbook.Properties.Author) ? "JJai" : workbook.Properties.Author;
        workbook.Properties.LastModifiedBy = "JJai";
        workbook.Properties.Comments = PdfUploader.Signature;

        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return (output.ToArray(), nextRow, nextRow - 1, false);
    }

    internal static string CleanCellText(string value) =>
        value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();

    // Mitigates Excel formula injection (CWE-1236) on untrusted email/PDF strings
    // by storing as literal text with Excel's quotePrefix flag when starting with a formula trigger.
    internal static void SetSafeText(IXLCell cell, string cleaned)
    {
        if (cleaned.Length == 0)
        {
            cell.Value = "";
            return;
        }
        cell.Value = cleaned;
        if (cleaned[0] is '=' or '+' or '-' or '@')
            cell.Style.IncludeQuotePrefix = true;
    }

    private static bool IsValidExcelFilename(string filename) =>
        filename.Length is > 5 and <= 150 &&
        !filename.StartsWith('.') &&
        filename.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) &&
        filename.Trim() == filename &&
        !filename.Any(c => c is < ' ' or '\x7f' || "\"*:<>?/\\|".Contains(c));

    private static bool TryReadDecimal(JsonElement root, string name, out decimal value)
    {
        value = 0m;
        if (!root.TryGetProperty(name, out var prop)) return false;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out value)) return true;
        if (prop.ValueKind == JsonValueKind.String &&
            decimal.TryParse(prop.GetString()?.Trim().Replace(',', '.'),
                NumberStyles.Number, CultureInfo.InvariantCulture, out value))
            return true;
        return false;
    }

    private static bool TryGetCellDecimal(IXLCell cell, out decimal value)
    {
        value = 0m;
        if (cell.Value.IsNumber)
        {
            value = (decimal)cell.Value.GetNumber();
            return true;
        }
        return decimal.TryParse(cell.GetString().Trim().Replace(',', '.'),
            NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    private static string FormatTimestamp()
    {
        var utc = DateTimeOffset.UtcNow;
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById("Europe/Prague");
            return TimeZoneInfo.ConvertTime(utc, tz).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }
        catch (TimeZoneNotFoundException)
        {
            try
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById("Central Europe Standard Time");
                return TimeZoneInfo.ConvertTime(utc, tz).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            }
            catch (TimeZoneNotFoundException)
            {
                return utc.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
            }
        }
    }

    private static UploadResult BadRequest(string code) => UploadResult.Error(HttpStatusCode.BadRequest, code);

    private sealed record ExistingWorkbook(bool Exists, byte[]? Bytes, string? ETag, string? WebUrl, UploadResult? Error)
    {
        public static readonly ExistingWorkbook Missing = new(false, null, null, null, null);
        public static ExistingWorkbook Failed(UploadResult error) => new(false, null, null, null, error);
    }
}
