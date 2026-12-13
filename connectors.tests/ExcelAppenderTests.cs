using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Xunit;

public sealed class ExcelAppenderTests
{
    private static readonly IReadOnlyDictionary<string, string> Folders =
        PdfUploader.ParseFolders("""{"elektrina":"ABCD!123"}""");

    [Fact]
    public async Task CreatesNewWorkbookWithCzechHeadersAndNumericValuesWhenMissing()
    {
        byte[]? uploadedBytes = null;
        var calls = 0;
        using var client = new HttpClient(new Handler(async (request, cancellation) =>
        {
            switch (++calls)
            {
                case 1:
                    Assert.Equal(HttpMethod.Get, request.Method);
                    Assert.Equal("graph.microsoft.com", request.RequestUri!.Host);
                    Assert.Contains("/ABCD%21123:/faktury-elektrina.xlsx", request.RequestUri.AbsolutePath);
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                case 2:
                    Assert.Equal(HttpMethod.Put, request.Method);
                    Assert.Equal("?@microsoft.graph.conflictBehavior=fail", request.RequestUri!.Query);
                    Assert.False(request.Headers.Contains("If-Match"));
                    uploadedBytes = await request.Content!.ReadAsByteArrayAsync(cancellation);
                    return new HttpResponseMessage(HttpStatusCode.Created)
                    {
                        Content = JsonContent.Create(new { id = "XLSX!1", webUrl = "https://onedrive.live.com/xlsx1" })
                    };
                case 3:
                    Assert.Equal(HttpMethod.Patch, request.Method);
                    Assert.Equal("/v1.0/me/drive/items/XLSX%211", request.RequestUri!.AbsolutePath);
                    return new HttpResponseMessage(HttpStatusCode.OK);
                default:
                    throw new InvalidOperationException($"Unexpected call {calls}");
            }
        }));

        var uploader = new PdfUploader(Folders, _ => Task.FromResult("example-token"), client);
        using var body = JsonBody(new
        {
            folder = "elektrina",
            period = "01.11.2026 – 30.11.2026",
            amount = 4900.80m,
            consumptionKwh = 1232m,
            supplier = "Pražská plynárenská, a.s.",
            invoiceNumber = "001126560220",
            dueDate = "29.12.2026",
            pdfFilename = "1126560220.pdf"
        });

        var result = await new ExcelAppender(uploader).AppendAsync(body, default);

        Assert.Equal(HttpStatusCode.Created, result.Status);
        var json = JsonSerializer.SerializeToElement(result.Body);
        Assert.True(json.GetProperty("created").GetBoolean());
        Assert.False(json.GetProperty("alreadyRecorded").GetBoolean());
        Assert.Equal(2, json.GetProperty("rowNumber").GetInt32());
        Assert.Equal(1, json.GetProperty("totalRows").GetInt32());
        Assert.True(json.GetProperty("signed").GetBoolean());
        Assert.Equal("https://onedrive.live.com/xlsx1", json.GetProperty("webUrl").GetString());

        Assert.NotNull(uploadedBytes);
        using var wb = new XLWorkbook(new MemoryStream(uploadedBytes));
        var ws = wb.Worksheet(ExcelAppender.SheetName);
        Assert.Equal("Časové období", ws.Cell(1, 1).GetString());
        Assert.Equal("Částka (Kč)", ws.Cell(1, 2).GetString());
        Assert.Equal("Spotřeba elektřiny (kWh)", ws.Cell(1, 3).GetString());
        Assert.Equal("01.11.2026 – 30.11.2026", ws.Cell(2, 1).GetString());
        Assert.Equal(4900.80, ws.Cell(2, 2).GetDouble(), 2);
        Assert.Equal(1232.0, ws.Cell(2, 3).GetDouble(), 3);
        Assert.Equal("001126560220", ws.Cell(2, 5).GetString());
        Assert.Equal("JJai", ws.Cell(2, 9).GetString());
        Assert.Equal("JJai", wb.Properties.Author);
    }

    [Fact]
    public async Task AppendsToExistingWorkbookWithoutSendingBearerToDownloadUrlAndUsesETag()
    {
        var (initialBytes, _, _, _) = ExcelAppender.UpdateWorkbook(null, new ElectricityExcelRow(
            "elektrina", "faktury-elektrina.xlsx", "01.10.2026 – 31.10.2026", 3100.50m, 820m,
            "Pražská plynárenská, a.s.", "INV-10", "29.11.2026", "inv10.pdf"));

        byte[]? updatedBytes = null;
        var calls = 0;
        using var client = new HttpClient(new Handler(async (request, cancellation) =>
        {
            switch (++calls)
            {
                case 1:
                    Assert.Equal(HttpMethod.Get, request.Method);
                    Assert.Equal("Bearer example-token", request.Headers.Authorization?.ToString());
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""
                            {
                              "id": "XLSX!1",
                              "eTag": "\"etag-v1\"",
                              "webUrl": "https://onedrive.live.com/xlsx1",
                              "@microsoft.graph.downloadUrl": "https://download.example.net/file.xlsx?sig=abc"
                            }
                            """, Encoding.UTF8, "application/json")
                    };
                case 2:
                    Assert.Equal(HttpMethod.Get, request.Method);
                    Assert.Equal("download.example.net", request.RequestUri!.Host);
                    Assert.Null(request.Headers.Authorization);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(initialBytes)
                    };
                case 3:
                    Assert.Equal(HttpMethod.Put, request.Method);
                    Assert.Equal("?@microsoft.graph.conflictBehavior=replace", request.RequestUri!.Query);
                    Assert.Equal("\"etag-v1\"", request.Headers.IfMatch.ToString());
                    updatedBytes = await request.Content!.ReadAsByteArrayAsync(cancellation);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new { id = "XLSX!1", webUrl = "https://onedrive.live.com/xlsx1" })
                    };
                case 4:
                    Assert.Equal(HttpMethod.Patch, request.Method);
                    return new HttpResponseMessage(HttpStatusCode.OK);
                default:
                    throw new InvalidOperationException($"Unexpected call {calls}");
            }
        }));

        var uploader = new PdfUploader(Folders, _ => Task.FromResult("example-token"), client);
        using var body = JsonBody(new
        {
            folder = "elektrina",
            period = "01.11.2026 – 30.11.2026",
            amount = 4900.80m,
            consumptionKwh = 1232m,
            supplier = "Pražská plynárenská, a.s.",
            invoiceNumber = "INV-11"
        });

        var result = await new ExcelAppender(uploader).AppendAsync(body, default);

        Assert.Equal(HttpStatusCode.OK, result.Status);
        var json = JsonSerializer.SerializeToElement(result.Body);
        Assert.False(json.GetProperty("created").GetBoolean());
        Assert.False(json.GetProperty("alreadyRecorded").GetBoolean());
        Assert.Equal(3, json.GetProperty("rowNumber").GetInt32());
        Assert.Equal(2, json.GetProperty("totalRows").GetInt32());

        Assert.NotNull(updatedBytes);
        using var wb = new XLWorkbook(new MemoryStream(updatedBytes));
        var ws = wb.Worksheet(ExcelAppender.SheetName);
        Assert.Equal("01.10.2026 – 31.10.2026", ws.Cell(2, 1).GetString());
        Assert.Equal("01.11.2026 – 30.11.2026", ws.Cell(3, 1).GetString());
        Assert.Equal(4900.80, ws.Cell(3, 2).GetDouble(), 2);
        Assert.Equal(1232.0, ws.Cell(3, 3).GetDouble(), 3);
    }

    [Fact]
    public void SkipsDuplicateInvoiceAndSanitizesFormulaInjection()
    {
        var row = new ElectricityExcelRow(
            "elektrina", "faktury-elektrina.xlsx", "=CMD|' /C calc'!A0", 1200m, 350m,
            "+EVIL", "@INV-1", "-2026-12-30", "faktura.pdf");

        var (bytes1, rowNum1, total1, dup1) = ExcelAppender.UpdateWorkbook(null, row);
        Assert.False(dup1);
        Assert.Equal(2, rowNum1);
        Assert.Equal(1, total1);

        using (var wb = new XLWorkbook(new MemoryStream(bytes1)))
        {
            var ws = wb.Worksheet(ExcelAppender.SheetName);
            foreach (var col in new[] { 1, 4, 5, 6 })
            {
                var cell = ws.Cell(2, col);
                Assert.False(cell.HasFormula);
                Assert.Equal(XLDataType.Text, cell.DataType);
                Assert.True(cell.Style.IncludeQuotePrefix);
            }
            Assert.Equal("=CMD|' /C calc'!A0", ws.Cell(2, 1).GetString());
            Assert.Equal("+EVIL", ws.Cell(2, 4).GetString());
            Assert.Equal("@INV-1", ws.Cell(2, 5).GetString());
            Assert.Equal("-2026-12-30", ws.Cell(2, 6).GetString());
            Assert.False(ws.Cell(2, 7).Style.IncludeQuotePrefix);
        }

        var (_, rowNum2, total2, dup2) = ExcelAppender.UpdateWorkbook(bytes1, row);
        Assert.True(dup2);
        Assert.Equal(2, rowNum2);
        Assert.Equal(1, total2);
    }

    [Fact]
    public async Task RetriesOnceOnPreconditionFailed()
    {
        var (v1Bytes, _, _, _) = ExcelAppender.UpdateWorkbook(null, new ElectricityExcelRow(
            "elektrina", "faktury-elektrina.xlsx", "01.09.2026 – 30.09.2026", 2000m, 500m));
        var (v2Bytes, _, _, _) = ExcelAppender.UpdateWorkbook(v1Bytes, new ElectricityExcelRow(
            "elektrina", "faktury-elektrina.xlsx", "01.10.2026 – 31.10.2026", 2500m, 600m));

        var putCount = 0;
        var getCount = 0;
        using var client = new HttpClient(new Handler((request, _) =>
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.Host == "graph.microsoft.com")
            {
                getCount++;
                var etag = getCount == 1 ? "\\\"e1\\\"" : "\\\"e2\\\"";
                var dl = getCount == 1 ? "https://dl.example.net/v1" : "https://dl.example.net/v2";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"id":"X1","eTag":"{{etag}}","@microsoft.graph.downloadUrl":"{{dl}}"}""",
                        Encoding.UTF8, "application/json")
                });
            }
            if (request.Method == HttpMethod.Get && request.RequestUri!.Host == "dl.example.net")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(request.RequestUri.AbsolutePath == "/v1" ? v1Bytes : v2Bytes)
                });
            }
            if (request.Method == HttpMethod.Put)
            {
                putCount++;
                if (putCount == 1)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PreconditionFailed));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { id = "X1", webUrl = "https://onedrive.live.com/x1" })
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }));

        var uploader = new PdfUploader(Folders, _ => Task.FromResult("token"), client);
        using var body = JsonBody(new
        {
            folder = "elektrina",
            period = "01.11.2026 – 30.11.2026",
            amount = 3000m,
            consumptionKwh = 700m
        });

        var result = await new ExcelAppender(uploader).AppendAsync(body, default);

        Assert.Equal(HttpStatusCode.OK, result.Status);
        Assert.Equal(2, putCount);
        var json = JsonSerializer.SerializeToElement(result.Body);
        Assert.Equal(4, json.GetProperty("rowNumber").GetInt32());
        Assert.Equal(3, json.GetProperty("totalRows").GetInt32());
    }

    [Theory]
    [InlineData("unknown", "faktury.xlsx", "11/2026", 100, 50)]
    [InlineData("elektrina", "../faktury.xlsx", "11/2026", 100, 50)]
    [InlineData("elektrina", "faktury.csv", "11/2026", 100, 50)]
    [InlineData("elektrina", "faktury.xlsx", "", 100, 50)]
    [InlineData("elektrina", "faktury.xlsx", "11/2026", 100, -5)]
    public async Task RejectsInvalidInputsBeforeRequestingCredentials(
        string folder, string filename, string period, decimal amount, decimal consumptionKwh)
    {
        using var client = new HttpClient();
        var uploader = new PdfUploader(Folders,
            _ => throw new InvalidOperationException("Must not call getToken"), client);
        using var body = JsonBody(new { folder, filename, period, amount, consumptionKwh });

        var result = await new ExcelAppender(uploader).AppendAsync(body, default);
        Assert.Equal(HttpStatusCode.BadRequest, result.Status);
    }

    private static MemoryStream JsonBody(object payload) =>
        new(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload)));

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
