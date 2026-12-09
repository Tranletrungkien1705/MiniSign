using System.Collections.Concurrent;
using PdfSharpCore.Drawing;
using PdfSharpCore.Fonts;
using PdfSharpCore.Pdf;

namespace VinaCore.Core.Pdf;

public sealed record VinaPdfKpi(string Label, string Value, string? Subtext = null);

public sealed record VinaPdfColumn(string Header, double WidthRatio = 1.0, bool AlignRight = false);

public sealed record VinaPdfSignOff(
    string LeftRole = "Người lập biểu",
    string LeftName = "Nhân viên nghiệp vụ",
    string RightRole = "Thủ trưởng đơn vị",
    string RightName = "Giám đốc / Quản lý",
    string? DateLabel = null);

public sealed class VinaPdfDocumentRequest
{
    public string Title { get; init; } = "BÁO CÁO NGHIỆP VỤ";
    public string? Subtitle { get; init; }
    public string SystemName { get; init; } = "VinaCore Platform";
    public string? DocumentCode { get; init; }
    public bool Landscape { get; init; }
    public IReadOnlyList<string> MetaLines { get; init; } = Array.Empty<string>();
    public IReadOnlyList<VinaPdfKpi> Kpis { get; init; } = Array.Empty<VinaPdfKpi>();
    public IReadOnlyList<VinaPdfColumn> Columns { get; init; } = Array.Empty<VinaPdfColumn>();
    public IReadOnlyList<IReadOnlyList<string>> Rows { get; init; } = Array.Empty<IReadOnlyList<string>>();
    public VinaPdfSignOff? SignOff { get; init; }
    public string? FooterNote { get; init; }
}

/// <summary>
/// Pure managed Unicode font resolver for PdfSharpCore on Linux (DejaVu Sans) and Windows (Arial/Segoe UI).
/// Zero native SkiaSharp dependencies (OOM-safe for 512MB Render containers).
/// </summary>
public sealed class VinaUnicodeFontResolver : IFontResolver
{
    private static readonly object InitLock = new();
    private static bool _initialized;
    private static readonly ConcurrentDictionary<string, byte[]> FontCache = new(StringComparer.OrdinalIgnoreCase);

    public string DefaultFontName => "VinaSans";

    public static void EnsureRegistered()
    {
        if (_initialized) return;
        lock (InitLock)
        {
            if (_initialized) return;
            try
            {
                // Note: In PdfSharpCore 1.3.65+, reading GlobalFontSettings.FontResolver lazy-inits a default resolver,
                // so always assign directly inside try/catch(InvalidOperationException) without checking `is null`.
                GlobalFontSettings.FontResolver = new VinaUnicodeFontResolver();
            }
            catch (InvalidOperationException)
            {
                // Another PdfSharpCore font resolver was already locked by the host app.
            }
            _initialized = true;
        }
    }

    public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic)
    {
        var suffix = (isBold, isItalic) switch
        {
            (true, true) => "-BoldItalic",
            (true, false) => "-Bold",
            (false, true) => "-Italic",
            _ => "-Regular"
        };
        return new FontResolverInfo($"VinaSans{suffix}");
    }

    public byte[] GetFont(string faceName)
    {
        return FontCache.GetOrAdd(faceName, LoadFontBytes);
    }

    private static byte[] LoadFontBytes(string faceName)
    {
        var isBold = faceName.Contains("Bold", StringComparison.OrdinalIgnoreCase);
        var isItalic = faceName.Contains("Italic", StringComparison.OrdinalIgnoreCase);

        var candidates = new List<string>();
        if (isBold && isItalic)
        {
            candidates.AddRange([
                "/usr/share/fonts/truetype/dejavu/DejaVuSans-BoldOblique.ttf",
                "/usr/share/fonts/dejavu/DejaVuSans-BoldOblique.ttf",
                @"C:\Windows\Fonts\arialbi.ttf",
                @"C:\Windows\Fonts\segoeuiz.ttf"
            ]);
        }
        else if (isBold)
        {
            candidates.AddRange([
                "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
                "/usr/share/fonts/dejavu/DejaVuSans-Bold.ttf",
                @"C:\Windows\Fonts\arialbd.ttf",
                @"C:\Windows\Fonts\segoeuib.ttf",
                @"C:\Windows\Fonts\tahomabd.ttf"
            ]);
        }
        else if (isItalic)
        {
            candidates.AddRange([
                "/usr/share/fonts/truetype/dejavu/DejaVuSans-Oblique.ttf",
                "/usr/share/fonts/dejavu/DejaVuSans-Oblique.ttf",
                @"C:\Windows\Fonts\ariali.ttf",
                @"C:\Windows\Fonts\segoeuii.ttf"
            ]);
        }

        candidates.AddRange([
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
            @"C:\Windows\Fonts\arial.ttf",
            @"C:\Windows\Fonts\segoeui.ttf",
            @"C:\Windows\Fonts\tahoma.ttf"
        ]);

        foreach (var path in candidates)
        {
            if (File.Exists(path))
            {
                return File.ReadAllBytes(path);
            }
        }

        throw new FileNotFoundException(
            $"No Unicode TTF font found for PdfSharpCore ({faceName}). Install fonts-dejavu-core on Linux or Arial on Windows.");
    }
}

public static class VinaPdfWriter
{
    private static readonly XColor PrimaryNavy = XColor.FromArgb(15, 23, 42);
    private static readonly XColor AccentBlue = XColor.FromArgb(37, 99, 235);
    private static readonly XColor BorderSlate = XColor.FromArgb(203, 213, 225);
    private static readonly XColor SoftBg = XColor.FromArgb(248, 250, 252);
    private static readonly XColor ZebraBg = XColor.FromArgb(241, 245, 249);
    private static readonly XColor MutedText = XColor.FromArgb(100, 116, 139);
    private static readonly XColor BodyText = XColor.FromArgb(30, 41, 59);

    public static byte[] Generate(VinaPdfDocumentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        VinaUnicodeFontResolver.EnsureRegistered();

        using var doc = new PdfDocument();
        doc.Info.Title = request.Title;
        doc.Info.Author = request.SystemName;
        doc.Info.Creator = "VinaCore.Core.Pdf";

        var fontTitle = new XFont("VinaSans", 15, XFontStyle.Bold);
        var fontSubtitle = new XFont("VinaSans", 9.5, XFontStyle.Regular);
        var fontSection = new XFont("VinaSans", 10, XFontStyle.Bold);
        var fontKpiLabel = new XFont("VinaSans", 8, XFontStyle.Regular);
        var fontKpiValue = new XFont("VinaSans", 12, XFontStyle.Bold);
        var fontTh = new XFont("VinaSans", 8.5, XFontStyle.Bold);
        var fontTd = new XFont("VinaSans", 8.2, XFontStyle.Regular);
        var fontFoot = new XFont("VinaSans", 7.8, XFontStyle.Regular);

        const double margin = 32;
        var pages = new List<PdfPage>();
        var gfxList = new List<XGraphics>();

        (PdfPage page, XGraphics gfx, double contentWidth, double pageHeight) NewPage()
        {
            var page = doc.AddPage();
            page.Size = PdfSharpCore.PageSize.A4;
            page.Orientation = request.Landscape
                ? PdfSharpCore.PageOrientation.Landscape
                : PdfSharpCore.PageOrientation.Portrait;
            var gfx = XGraphics.FromPdfPage(page);
            pages.Add(page);
            gfxList.Add(gfx);
            return (page, gfx, page.Width.Point - (margin * 2), page.Height.Point);
        }

        try
        {
            var current = NewPage();
            var y = margin;
            var contentW = current.contentWidth;
            var bottomLimit = current.pageHeight - 44;

            // Header Banner
            const double bannerH = 56;
            current.gfx.DrawRectangle(new XSolidBrush(PrimaryNavy), margin, y, contentW, bannerH);
            current.gfx.DrawRectangle(new XSolidBrush(AccentBlue), margin, y, 5, bannerH);
            current.gfx.DrawString(
                request.SystemName.ToUpperInvariant(),
                fontKpiLabel,
                new XSolidBrush(XColor.FromArgb(147, 197, 253)),
                new XRect(margin + 14, y + 8, contentW - 140, 14),
                XStringFormats.TopLeft);
            current.gfx.DrawString(
                ClipText(current.gfx, request.Title, fontTitle, contentW - 150),
                fontTitle,
                XBrushes.White,
                new XRect(margin + 14, y + 23, contentW - 150, 24),
                XStringFormats.TopLeft);

            var rightMeta = string.IsNullOrWhiteSpace(request.DocumentCode)
                ? DateTime.UtcNow.AddHours(7).ToString("dd/MM/yyyy HH:mm")
                : $"{request.DocumentCode} | {DateTime.UtcNow.AddHours(7):dd/MM/yyyy}";
            current.gfx.DrawString(
                rightMeta,
                fontKpiLabel,
                new XSolidBrush(XColor.FromArgb(226, 232, 240)),
                new XRect(margin + 14, y + 10, contentW - 24, 14),
                XStringFormats.TopRight);

            y += bannerH + 10;

            if (!string.IsNullOrWhiteSpace(request.Subtitle))
            {
                current.gfx.DrawString(
                    ClipText(current.gfx, request.Subtitle, fontSubtitle, contentW),
                    fontSubtitle,
                    new XSolidBrush(MutedText),
                    new XRect(margin, y, contentW, 15),
                    XStringFormats.TopLeft);
                y += 16;
            }

            if (request.MetaLines.Count > 0)
            {
                var metaText = string.Join("   •   ", request.MetaLines.Where(m => !string.IsNullOrWhiteSpace(m)));
                if (!string.IsNullOrEmpty(metaText))
                {
                    current.gfx.DrawString(
                        ClipText(current.gfx, metaText, fontFoot, contentW),
                        fontFoot,
                        new XSolidBrush(BodyText),
                        new XRect(margin, y, contentW, 13),
                        XStringFormats.TopLeft);
                    y += 15;
                }
            }

            // KPI Cards
            if (request.Kpis.Count > 0)
            {
                var perRow = Math.Min(4, request.Kpis.Count);
                var gap = 8.0;
                var cardW = (contentW - gap * (perRow - 1)) / perRow;
                const double cardH = 48;

                for (var i = 0; i < request.Kpis.Count; i++)
                {
                    var colIdx = i % perRow;
                    if (i > 0 && colIdx == 0)
                    {
                        y += cardH + gap;
                    }
                    var kpi = request.Kpis[i];
                    var cx = margin + colIdx * (cardW + gap);
                    current.gfx.DrawRectangle(new XPen(BorderSlate, 0.75), new XSolidBrush(SoftBg), cx, y, cardW, cardH);
                    current.gfx.DrawString(
                        ClipText(current.gfx, kpi.Label, fontKpiLabel, cardW - 14),
                        fontKpiLabel,
                        new XSolidBrush(MutedText),
                        new XRect(cx + 7, y + 6, cardW - 14, 12),
                        XStringFormats.TopLeft);
                    current.gfx.DrawString(
                        ClipText(current.gfx, kpi.Value, fontKpiValue, cardW - 14),
                        fontKpiValue,
                        new XSolidBrush(PrimaryNavy),
                        new XRect(cx + 7, y + 20, cardW - 14, 18),
                        XStringFormats.TopLeft);
                }

                y += cardH + 14;
            }

            // Table Section
            if (request.Columns.Count > 0)
            {
                var totalRatio = request.Columns.Sum(c => c.WidthRatio > 0 ? c.WidthRatio : 1.0);
                var colWidths = request.Columns
                    .Select(c => contentW * ((c.WidthRatio > 0 ? c.WidthRatio : 1.0) / totalRatio))
                    .ToArray();

                const double headerH = 22;
                const double rowH = 20;

                void DrawTableHeader(XGraphics g, ref double curY)
                {
                    g.DrawRectangle(new XSolidBrush(PrimaryNavy), margin, curY, contentW, headerH);
                    var x = margin;
                    for (var c = 0; c < request.Columns.Count; c++)
                    {
                        var col = request.Columns[c];
                        var w = colWidths[c];
                        var fmt = col.AlignRight ? XStringFormats.CenterRight : XStringFormats.CenterLeft;
                        g.DrawString(
                            ClipText(g, col.Header, fontTh, w - 8),
                            fontTh,
                            XBrushes.White,
                            new XRect(x + 4, curY, w - 8, headerH),
                            fmt);
                        x += w;
                    }
                    curY += headerH;
                }

                DrawTableHeader(current.gfx, ref y);

                for (var r = 0; r < request.Rows.Count; r++)
                {
                    if (y + rowH > bottomLimit)
                    {
                        current = NewPage();
                        contentW = current.contentWidth;
                        bottomLimit = current.pageHeight - 44;
                        y = margin;
                        current.gfx.DrawString(
                            $"{request.Title} (tiếp theo)",
                            fontSection,
                            new XSolidBrush(PrimaryNavy),
                            new XRect(margin, y, contentW, 16),
                            XStringFormats.TopLeft);
                        y += 20;
                        DrawTableHeader(current.gfx, ref y);
                    }

                    var row = request.Rows[r];
                    var bgBrush = r % 2 == 1 ? new XSolidBrush(ZebraBg) : XBrushes.White;
                    current.gfx.DrawRectangle(new XPen(BorderSlate, 0.4), bgBrush, margin, y, contentW, rowH);

                    var x = margin;
                    for (var c = 0; c < request.Columns.Count; c++)
                    {
                        var col = request.Columns[c];
                        var w = colWidths[c];
                        var val = c < row.Count ? row[c] ?? string.Empty : string.Empty;
                        var fmt = col.AlignRight ? XStringFormats.CenterRight : XStringFormats.CenterLeft;
                        current.gfx.DrawString(
                            ClipText(current.gfx, val, fontTd, w - 8),
                            fontTd,
                            new XSolidBrush(BodyText),
                            new XRect(x + 4, y, w - 8, rowH),
                            fmt);
                        x += w;
                    }
                    y += rowH;
                }
            }

            // Legal Sign-Off Block
            if (request.SignOff is not null)
            {
                if (y + 82 > bottomLimit)
                {
                    current = NewPage();
                    contentW = current.contentWidth;
                    y = margin;
                }
                else
                {
                    y += 18;
                }

                var dateText = request.SignOff.DateLabel
                    ?? $"Ngày {DateTime.UtcNow.AddHours(7):dd} tháng {DateTime.UtcNow.AddHours(7):MM} năm {DateTime.UtcNow.AddHours(7):yyyy}";

                var halfW = contentW / 2;
                current.gfx.DrawString(
                    dateText,
                    fontFoot,
                    new XSolidBrush(MutedText),
                    new XRect(margin + halfW, y, halfW, 13),
                    XStringFormats.TopCenter);
                y += 14;

                current.gfx.DrawString(
                    request.SignOff.LeftRole,
                    fontTh,
                    new XSolidBrush(PrimaryNavy),
                    new XRect(margin, y, halfW, 15),
                    XStringFormats.TopCenter);
                current.gfx.DrawString(
                    request.SignOff.RightRole,
                    fontTh,
                    new XSolidBrush(PrimaryNavy),
                    new XRect(margin + halfW, y, halfW, 15),
                    XStringFormats.TopCenter);

                y += 42;
                current.gfx.DrawString(
                    request.SignOff.LeftName,
                    fontSubtitle,
                    new XSolidBrush(BodyText),
                    new XRect(margin, y, halfW, 14),
                    XStringFormats.TopCenter);
                current.gfx.DrawString(
                    request.SignOff.RightName,
                    fontSubtitle,
                    new XSolidBrush(BodyText),
                    new XRect(margin + halfW, y, halfW, 14),
                    XStringFormats.TopCenter);
            }

            // Page Footers
            var totalPages = pages.Count;
            var footNote = string.IsNullOrWhiteSpace(request.FooterNote)
                ? $"{request.SystemName} • Chuẩn xuất bản PDF Unicode VinaCore"
                : request.FooterNote;

            for (var i = 0; i < totalPages; i++)
            {
                var p = pages[i];
                var g = gfxList[i];
                var pw = p.Width.Point - (margin * 2);
                var fy = p.Height.Point - 28;
                g.DrawLine(new XPen(BorderSlate, 0.5), margin, fy - 4, margin + pw, fy - 4);
                g.DrawString(
                    ClipText(g, footNote, fontFoot, pw - 90),
                    fontFoot,
                    new XSolidBrush(MutedText),
                    new XRect(margin, fy, pw - 90, 14),
                    XStringFormats.TopLeft);
                g.DrawString(
                    $"Trang {i + 1} / {totalPages}",
                    fontFoot,
                    new XSolidBrush(MutedText),
                    new XRect(margin, fy, pw, 14),
                    XStringFormats.TopRight);
            }
        }
        finally
        {
            foreach (var g in gfxList)
            {
                g.Dispose();
            }
        }

        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    private static string ClipText(XGraphics gfx, string? text, XFont font, double maxWidth)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var clean = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (maxWidth <= 8 || gfx.MeasureString(clean, font).Width <= maxWidth)
        {
            return clean;
        }

        const string ellipsis = "…";
        var len = clean.Length;
        while (len > 1)
        {
            len--;
            var candidate = string.Concat(clean.AsSpan(0, len), ellipsis);
            if (gfx.MeasureString(candidate, font).Width <= maxWidth)
            {
                return candidate;
            }
        }
        return ellipsis;
    }
}
