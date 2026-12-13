using System.Text.RegularExpressions;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace JJai.EmailTrigger;

internal sealed class DejaVuFontResolver : IFontResolver
{
    public const string FontFamily = "JJaiSans";

    private readonly string _regular;
    private readonly string _bold;
    private readonly string _italic;
    private readonly string _boldItalic;

    public DejaVuFontResolver(string fontDir)
    {
        var dir = ResolveFontDirectory(fontDir);
        if (dir is null)
            throw new InvalidOperationException($"Czech-capable TrueType fonts are missing in {fontDir}");

        (_regular, _bold, _italic, _boldItalic) = dir.Value;
    }

    private static (string Regular, string Bold, string Italic, string BoldItalic)? ResolveFontDirectory(string fontDir)
    {
        // Primary: DejaVu Sans in Linux container (/usr/share/fonts/truetype/dejavu).
        var reg = Path.Combine(fontDir, "DejaVuSans.ttf");
        var bold = Path.Combine(fontDir, "DejaVuSans-Bold.ttf");
        if (File.Exists(reg) && File.Exists(bold))
        {
            var oblique = Path.Combine(fontDir, "DejaVuSans-Oblique.ttf");
            var boldOblique = Path.Combine(fontDir, "DejaVuSans-BoldOblique.ttf");
            return (reg, bold, File.Exists(oblique) ? oblique : reg, File.Exists(boldOblique) ? boldOblique : bold);
        }

        // Fallback for local Windows dev/test runs: Segoe UI or Arial (both carry full Czech Latin Extended-A).
        var winFonts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");
        foreach (var set in new[]
        {
            ("segoeui.ttf", "segoeuib.ttf", "segoeuii.ttf", "segoeuiz.ttf"),
            ("arial.ttf", "arialbd.ttf", "ariali.ttf", "arialbi.ttf"),
        })
        {
            var r = Path.Combine(winFonts, set.Item1);
            var b = Path.Combine(winFonts, set.Item2);
            if (File.Exists(r) && File.Exists(b))
            {
                var i = Path.Combine(winFonts, set.Item3);
                var bi = Path.Combine(winFonts, set.Item4);
                return (r, b, File.Exists(i) ? i : r, File.Exists(bi) ? bi : b);
            }
        }

        return null;
    }

    public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
    {
        var key = (bold, italic) switch
        {
            (true, true) => "JJaiSans#bi",
            (true, false) => "JJaiSans#b",
            (false, true) => "JJaiSans#i",
            _ => "JJaiSans#r",
        };
        return new FontResolverInfo(key);
    }

    public byte[]? GetFont(string faceName) => faceName switch
    {
        "JJaiSans#bi" => File.ReadAllBytes(_boldItalic),
        "JJaiSans#b" => File.ReadAllBytes(_bold),
        "JJaiSans#i" => File.ReadAllBytes(_italic),
        _ => File.ReadAllBytes(_regular),
    };
}

public static partial class WorkspacePdfBuilder
{
    public const string Signature = "JJai";
    private static readonly object FontLock = new();
    private static bool _fontResolverConfigured;

    private static void EnsureFonts(string fontDir)
    {
        if (_fontResolverConfigured)
            return;

        lock (FontLock)
        {
            if (_fontResolverConfigured)
                return;
            GlobalFontSettings.FontResolver = new DejaVuFontResolver(fontDir);
            _fontResolverConfigured = true;
        }
    }

    /// <summary>
    /// Renders simple Markdown to a signed A4 PDF with Czech diacritics, JJai footer, and closing signature.
    /// </summary>
    public static int BuildPdf(string targetPath, string title, string content, string language, string fontDir)
    {
        EnsureFonts(fontDir);

        var (credit, pageWord) = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase)
            ? ("Created by assistant JJai", "Page")
            : ("Vytvořil asistent JJai", "Strana");
        var stamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm");

        var doc = new Document();
        doc.Info.Title = title;
        doc.Info.Author = Signature;
        doc.Info.Subject = credit;

        ConfigureStyles(doc);

        var section = doc.AddSection();
        section.PageSetup = doc.DefaultPageSetup.Clone();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.LeftMargin = Unit.FromMillimeter(18);
        section.PageSetup.RightMargin = Unit.FromMillimeter(18);
        section.PageSetup.TopMargin = Unit.FromMillimeter(18);
        section.PageSetup.BottomMargin = Unit.FromMillimeter(20);
        section.PageSetup.FooterDistance = Unit.FromMillimeter(8);

        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Font.Name = DejaVuFontResolver.FontFamily;
        footer.Format.Font.Size = 8;
        footer.Format.Font.Color = Colors.Gray;
        footer.Format.TabStops.AddTabStop(Unit.FromMillimeter(174), TabAlignment.Right);
        footer.AddText($"{credit} · {stamp}");
        footer.AddTab();
        footer.AddText($"{pageWord} ");
        footer.AddPageField();

        if (!string.IsNullOrWhiteSpace(title))
        {
            var titlePara = section.AddParagraph();
            titlePara.Style = "JJaiTitle";
            AppendInlineFormatted(titlePara, title.Trim());
        }

        RenderMarkdownBlocks(section, content);

        var signPara = section.AddParagraph();
        signPara.Style = "JJaiSign";
        signPara.AddText($"— {Signature}");

        var renderer = new PdfDocumentRenderer { Document = doc };
        renderer.RenderDocument();
        renderer.PdfDocument.Info.Creator = "JJai (Hermes)";

        var pageCount = renderer.PdfDocument.PageCount;
        var dir = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(dir);
        var tmpPath = Path.Combine(dir, "." + Path.GetFileName(targetPath) + ".tmp");
        try
        {
            renderer.PdfDocument.Save(tmpPath);
            File.Move(tmpPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmpPath))
                File.Delete(tmpPath);
        }

        return pageCount;
    }

    private static void ConfigureStyles(Document doc)
    {
        var normal = doc.Styles[StyleNames.Normal]!;
        normal.Font.Name = DejaVuFontResolver.FontFamily;
        normal.Font.Size = 10.5;
        normal.ParagraphFormat.LineSpacingRule = LineSpacingRule.AtLeast;
        normal.ParagraphFormat.LineSpacing = 14.5;
        normal.ParagraphFormat.SpaceAfter = 6;

        var title = doc.Styles.AddStyle("JJaiTitle", StyleNames.Normal);
        title.Font.Bold = true;
        title.Font.Size = 18;
        title.ParagraphFormat.LineSpacing = 23;
        title.ParagraphFormat.SpaceAfter = 10;

        var h1 = doc.Styles.AddStyle("JJaiH1", StyleNames.Normal);
        h1.Font.Bold = true;
        h1.Font.Size = 15;
        h1.ParagraphFormat.LineSpacing = 19;
        h1.ParagraphFormat.SpaceBefore = 8;

        var h2 = doc.Styles.AddStyle("JJaiH2", StyleNames.Normal);
        h2.Font.Bold = true;
        h2.Font.Size = 13;
        h2.ParagraphFormat.LineSpacing = 17;
        h2.ParagraphFormat.SpaceBefore = 6;

        var h3 = doc.Styles.AddStyle("JJaiH3", StyleNames.Normal);
        h3.Font.Bold = true;
        h3.Font.Size = 11.5;
        h3.ParagraphFormat.LineSpacing = 15;
        h3.ParagraphFormat.SpaceBefore = 4;

        var bullet = doc.Styles.AddStyle("JJaiBullet", StyleNames.Normal);
        bullet.ParagraphFormat.LeftIndent = 16;
        bullet.ParagraphFormat.FirstLineIndent = -12;
        bullet.ParagraphFormat.SpaceAfter = 2;

        var sign = doc.Styles.AddStyle("JJaiSign", StyleNames.Normal);
        sign.Font.Bold = true;
        sign.ParagraphFormat.SpaceBefore = 10;
    }

    private static void RenderMarkdownBlocks(Section section, string content)
    {
        var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var paragraph = new List<string>();
        var contentWidth = Unit.FromMillimeter(174); // A4 (210mm) - 2 * 18mm margin

        void Flush()
        {
            if (paragraph.Count == 0)
                return;
            var p = section.AddParagraph();
            for (var idx = 0; idx < paragraph.Count; idx++)
            {
                if (idx > 0)
                    p.AddLineBreak();
                AppendInlineFormatted(p, paragraph[idx]);
            }
            paragraph.Clear();
        }

        var i = 0;
        while (i < lines.Length)
        {
            var stripped = lines[i].Trim();
            if (string.IsNullOrEmpty(stripped))
            {
                Flush();
            }
            else if (stripped.StartsWith('|'))
            {
                Flush();
                var block = new List<string>();
                while (i < lines.Length && lines[i].Trim().StartsWith('|'))
                {
                    block.Add(lines[i].Trim());
                    i++;
                }

                var hasHeader = block.Count > 1 && TableRulePattern().IsMatch(block[1]);
                var rows = block
                    .Where(row => !TableRulePattern().IsMatch(row))
                    .Select(SplitCells)
                    .ToList();

                if (rows.Count > 0)
                {
                    var cols = rows.Max(r => r.Count);
                    if (cols > 0)
                    {
                        var table = section.AddTable();
                        table.Borders.Width = 0.4;
                        table.Borders.Color = Color.FromRgb(0x9a, 0xa5, 0xb1);
                        table.LeftPadding = 4;
                        table.RightPadding = 4;
                        table.Format.SpaceAfter = 0;
                        table.Rows.LeftIndent = 0;

                        var colWidth = Unit.FromPoint(contentWidth.Point / cols);
                        for (var c = 0; c < cols; c++)
                            table.AddColumn(colWidth);

                        for (var r = 0; r < rows.Count; r++)
                        {
                            var row = table.AddRow();
                            row.VerticalAlignment = VerticalAlignment.Top;
                            row.TopPadding = 3;
                            row.BottomPadding = 3;

                            var isHeaderRow = hasHeader && r == 0;
                            if (isHeaderRow)
                            {
                                row.HeadingFormat = true;
                                row.Shading.Color = Color.FromRgb(0xe4, 0xe9, 0xef);
                            }

                            for (var c = 0; c < cols; c++)
                            {
                                var cellText = c < rows[r].Count ? rows[r][c] : string.Empty;
                                var cellPara = row.Cells[c].AddParagraph();
                                cellPara.Format.Font.Size = 9.5;
                                cellPara.Format.LineSpacing = 12.5;
                                cellPara.Format.SpaceAfter = 0;
                                if (isHeaderRow)
                                    cellPara.Format.Font.Bold = true;
                                AppendInlineFormatted(cellPara, cellText);
                            }
                        }

                        var spacer = section.AddParagraph();
                        spacer.Format.Font.Size = 2;
                        spacer.Format.SpaceAfter = 4;
                    }
                }
                continue;
            }
            else if (HorizontalRulePattern().IsMatch(stripped))
            {
                Flush();
                var hr = section.AddParagraph();
                hr.Format.Borders.Bottom.Width = 0.5;
                hr.Format.Borders.Bottom.Color = Colors.Gray;
                hr.Format.SpaceBefore = 4;
                hr.Format.SpaceAfter = 6;
            }
            else if (HeadingPattern().Match(stripped) is { Success: true } heading)
            {
                Flush();
                var level = Math.Min(heading.Groups[1].Value.Length, 3);
                var p = section.AddParagraph();
                p.Style = $"JJaiH{level}";
                AppendInlineFormatted(p, heading.Groups[2].Value);
            }
            else if (BulletPattern().Match(stripped) is { Success: true } bullet)
            {
                Flush();
                var p = section.AddParagraph();
                p.Style = "JJaiBullet";
                p.AddText("• ");
                AppendInlineFormatted(p, bullet.Groups[1].Value);
            }
            else if (NumberedPattern().Match(stripped) is { Success: true } num)
            {
                Flush();
                var p = section.AddParagraph();
                p.Style = "JJaiBullet";
                p.AddText(num.Groups[1].Value + " ");
                AppendInlineFormatted(p, num.Groups[2].Value);
            }
            else
            {
                paragraph.Add(stripped);
            }

            i++;
        }

        Flush();
    }

    private static List<string> SplitCells(string line) =>
        line.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToList();

    private static void AppendInlineFormatted(Paragraph p, string text)
    {
        var pos = 0;
        foreach (Match m in InlineTokenPattern().Matches(text))
        {
            if (m.Index > pos)
                p.AddText(text[pos..m.Index]);

            if (m.Groups["linkLabel"].Success)
            {
                var link = p.AddHyperlink(m.Groups["linkUrl"].Value, HyperlinkType.Web);
                var ft = link.AddFormattedText(m.Groups["linkLabel"].Value);
                ft.Color = Colors.Blue;
            }
            else if (m.Groups["bold1"].Success || m.Groups["bold2"].Success)
            {
                var content = m.Groups["bold1"].Success ? m.Groups["bold1"].Value : m.Groups["bold2"].Value;
                p.AddFormattedText(content, TextFormat.Bold);
            }
            else if (m.Groups["italic"].Success)
            {
                p.AddFormattedText(m.Groups["italic"].Value, TextFormat.Italic);
            }
            else if (m.Groups["code"].Success)
            {
                p.AddText(m.Groups["code"].Value);
            }

            pos = m.Index + m.Length;
        }

        if (pos < text.Length)
            p.AddText(text[pos..]);
    }

    [GeneratedRegex(@"^\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?$")]
    private static partial Regex TableRulePattern();

    [GeneratedRegex(@"^(-{3,}|\*{3,}|_{3,})$")]
    private static partial Regex HorizontalRulePattern();

    [GeneratedRegex(@"^(#{1,4})\s+(.*)$")]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(@"^[-*•+]\s+(.*)$")]
    private static partial Regex BulletPattern();

    [GeneratedRegex(@"^(\d{1,3}[.)])\s+(.*)$")]
    private static partial Regex NumberedPattern();

    [GeneratedRegex(
        @"\[(?<linkLabel>[^\]]+)\]\((?<linkUrl>https?://[^)\s]+)\)"
      + @"|\*\*(?<bold1>.+?)\*\*"
      + @"|__(?<bold2>.+?)__"
      + @"|(?<![\w*])\*(?!\s)(?<italic>.+?)(?<!\s)\*(?![\w*])"
      + @"|`(?<code>[^`]+)`")]
    private static partial Regex InlineTokenPattern();
}
