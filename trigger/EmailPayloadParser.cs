using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace JJai.EmailTrigger;

public sealed record SavedPdf(
    string OriginalName,
    string Filename,
    string WorkspacePath,
    int SizeBytes,
    string ExtractedText);

public static partial class EmailPayloadParser
{
    private static readonly byte[] PdfMagic = "%PDF-"u8.ToArray();

    public static bool TryGetPropertyIgnoreCase(JsonElement element, out JsonElement value, params string[] names)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in names)
            {
                foreach (var prop in element.EnumerateObject())
                {
                    if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) &&
                        prop.Value.ValueKind != JsonValueKind.Null &&
                        prop.Value.ValueKind != JsonValueKind.Undefined)
                    {
                        value = prop.Value;
                        return true;
                    }
                }
            }
        }

        value = default;
        return false;
    }

    public static string GetStringIgnoreCase(JsonElement element, params string[] names)
    {
        if (!TryGetPropertyIgnoreCase(element, out var val, names))
            return string.Empty;

        return val.ValueKind == JsonValueKind.String ? val.GetString() ?? string.Empty : val.ToString();
    }

    public static List<JsonElement> ExtractMessages(JsonElement payload)
    {
        if (payload.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return [];

        if (payload.ValueKind == JsonValueKind.Array)
            return payload.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => e.Clone()).ToList();

        if (payload.ValueKind != JsonValueKind.Object)
            return [];

        if (TryGetPropertyIgnoreCase(payload, out var val, "value") && val.ValueKind == JsonValueKind.Array)
            return val.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => e.Clone()).ToList();

        if (TryGetPropertyIgnoreCase(payload, out var body, "body") &&
            body.ValueKind is JsonValueKind.Object or JsonValueKind.Array &&
            !TryGetPropertyIgnoreCase(payload, out _, "subject", "from", "id", "attachments"))
        {
            return ExtractMessages(body);
        }

        return [payload.Clone()];
    }

    public static string ExtractSender(JsonElement msg)
    {
        if (!TryGetPropertyIgnoreCase(msg, out var rawFrom, "from", "sender"))
            return string.Empty;

        if (rawFrom.ValueKind == JsonValueKind.String)
            return (rawFrom.GetString() ?? string.Empty).Trim();

        if (rawFrom.ValueKind == JsonValueKind.Object)
        {
            if (TryGetPropertyIgnoreCase(rawFrom, out var ea, "emailAddress") && ea.ValueKind == JsonValueKind.Object)
            {
                var name = GetStringIgnoreCase(ea, "name").Trim();
                var addr = GetStringIgnoreCase(ea, "address").Trim();
                if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(addr))
                    return $"{name} <{addr}>";
                return !string.IsNullOrEmpty(addr) ? addr : name;
            }

            var directAddr = GetStringIgnoreCase(rawFrom, "address").Trim();
            if (!string.IsNullOrEmpty(directAddr))
                return directAddr;
        }

        return string.Empty;
    }

    public static string ExtractBodyText(JsonElement msg)
    {
        var content = string.Empty;
        if (TryGetPropertyIgnoreCase(msg, out var rawBody, "body"))
        {
            if (rawBody.ValueKind == JsonValueKind.Object)
                content = GetStringIgnoreCase(rawBody, "content");
            else if (rawBody.ValueKind == JsonValueKind.String)
                content = rawBody.GetString() ?? string.Empty;
        }

        if (string.IsNullOrEmpty(content))
            content = GetStringIgnoreCase(msg, "bodyPreview");

        var text = HtmlSanitizer.StripHtml(content);
        if (text.Length > TriggerOptions.MaxBodyChars)
            text = text[..TriggerOptions.MaxBodyChars] + "\n...[truncated]";

        return text;
    }

    public static string MessageFingerprint(JsonElement msg)
    {
        var msgId = GetStringIgnoreCase(msg, "id", "internetMessageId", "messageId").Trim();
        if (!string.IsNullOrEmpty(msgId))
            return msgId;

        var preview = GetStringIgnoreCase(msg, "bodyPreview");
        if (preview.Length > 200)
            preview = preview[..200];

        var seed = JsonSerializer.Serialize(new[]
        {
            ExtractSender(msg),
            GetStringIgnoreCase(msg, "subject"),
            GetStringIgnoreCase(msg, "receivedDateTime", "dateTimeReceived"),
            preview,
        });
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(seed)));
        return "sha256:" + hash[..32];
    }

    public static string SanitizePdfFilename(string? name, int index)
    {
        var raw = (name ?? string.Empty).Replace('\\', '/');
        var lastSlash = raw.LastIndexOf('/');
        var baseName = (lastSlash >= 0 ? raw[(lastSlash + 1)..] : raw).Trim();
        baseName = UnsafeFilenameChars().Replace(baseName, "_").Trim('.', '_', '-');
        if (string.IsNullOrEmpty(baseName))
            baseName = $"attachment_{index}";
        if (!baseName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            baseName += ".pdf";
        if (baseName.Length > 120)
            baseName = baseName[..116] + ".pdf";
        return baseName;
    }

    public static (List<SavedPdf> Saved, List<string> Skipped) SavePdfAttachments(
        JsonElement msg,
        string runDir,
        string workspace,
        ILogger? logger = null)
    {
        var saved = new List<SavedPdf>();
        var skipped = new List<string>();

        if (!TryGetPropertyIgnoreCase(msg, out var rawAtts, "attachments") || rawAtts.ValueKind != JsonValueKind.Array)
            return (saved, skipped);

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var idx = 0;

        foreach (var att in rawAtts.EnumerateArray())
        {
            idx++;
            if (att.ValueKind != JsonValueKind.Object)
                continue;

            var rawName = GetStringIgnoreCase(att, "name");
            if (string.IsNullOrEmpty(rawName))
                rawName = $"attachment_{idx}";

            var contentType = GetStringIgnoreCase(att, "contentType").ToLowerInvariant();
            var isInline = TryGetPropertyIgnoreCase(att, out var inlineEl, "isInline") &&
                           inlineEl.ValueKind == JsonValueKind.True;
            var isPdf = contentType.Contains("pdf", StringComparison.Ordinal) ||
                        rawName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

            if (!isPdf)
            {
                if (!isInline)
                    skipped.Add($"{rawName} (not PDF: {(string.IsNullOrEmpty(contentType) ? "unknown" : contentType)})");
                continue;
            }

            if (!TryGetPropertyIgnoreCase(att, out var b64El, "contentBytes") ||
                b64El.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(b64El.GetString()))
            {
                skipped.Add($"{rawName} (missing contentBytes)");
                continue;
            }

            var data = DecodeBase64(b64El.GetString()!);
            if (data is null || data.Length == 0)
            {
                skipped.Add($"{rawName} (invalid base64)");
                continue;
            }

            if (data.Length > TriggerOptions.MaxPdfBytes)
            {
                skipped.Add($"{rawName} (exceeds 4 MiB limit: {data.Length} B)");
                continue;
            }

            if (!data.AsSpan().StartsWith(PdfMagic))
            {
                skipped.Add($"{rawName} (not a valid PDF header)");
                continue;
            }

            var filename = SanitizePdfFilename(rawName, idx);
            var stem = Path.GetFileNameWithoutExtension(filename);
            var ext = Path.GetExtension(filename);
            var candidate = filename;
            var n = 2;
            while (!usedNames.Add(candidate))
            {
                candidate = $"{stem}_{n}{ext}";
                n++;
            }

            Directory.CreateDirectory(runDir);
            var dest = Path.Combine(runDir, candidate);
            File.WriteAllBytes(dest, data);

            var relPath = Path.GetRelativePath(workspace, dest).Replace('\\', '/');
            var extracted = ExtractPdfText(dest, logger);
            saved.Add(new SavedPdf(rawName, candidate, relPath, data.Length, extracted));
        }

        return (saved, skipped);
    }

    public static string ExtractPdfText(string pdfPath, ILogger? logger = null)
    {
        try
        {
            using var document = PdfDocument.Open(pdfPath);
            var chunks = new List<string>();
            var total = 0;

            foreach (var page in document.GetPages())
            {
                var pageText = (ContentOrderTextExtractor.GetText(page) ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(pageText))
                    continue;

                var remaining = TriggerOptions.MaxPdfTextChars - total;
                if (remaining <= 0)
                {
                    chunks.Add("...[truncated]");
                    break;
                }

                if (pageText.Length > remaining)
                {
                    chunks.Add(pageText[..remaining] + "...[truncated]");
                    break;
                }

                chunks.Add(pageText);
                total += pageText.Length;
            }

            return string.Join("\n\n", chunks);
        }
        catch (Exception ex)
        {
            logger?.LogWarning("PDF text extraction failed for {FileName}: {Error}", Path.GetFileName(pdfPath), ex.Message);
            return string.Empty;
        }
    }

    private static byte[]? DecodeBase64(string value)
    {
        var cleaned = AllWhitespace().Replace(value, string.Empty);
        if (string.IsNullOrEmpty(cleaned))
            return null;

        try
        {
            return Convert.FromBase64String(cleaned);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"[^A-Za-z0-9._-]+")]
    private static partial Regex UnsafeFilenameChars();

    [GeneratedRegex(@"\s+")]
    private static partial Regex AllWhitespace();
}
