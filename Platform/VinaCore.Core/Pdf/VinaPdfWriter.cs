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
    string? DateLabel = null,
    string? CenterRole = null,
    string? CenterName = null);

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
    public const int MaxPdfRows = 2000;
    private const string TruncatedFooterNote = "Hiển thị 2.000 dòng đầu; xuất Excel để lấy toàn bộ dữ liệu";

    private static readonly XColor PrimaryNavy = XColor.FromArgb(15, 23, 42);
    private static readonly XColor AccentBlue = XColor.FromArgb(37, 99, 235);
    private static readonly XColor BorderSlate = XColor.FromArgb(203, 213, 225);
    private static readonly XColor SoftBg = XColor.FromArgb(248, 250, 252);
    private static readonly XColor ZebraBg = XColor.FromArgb(241, 245, 249);
    private static readonly XColor MutedText = XColor.FromArgb(100, 116, 139);
    private static readonly XColor BodyText = XColor.FromArgb(30, 41, 59);

    private static readonly XSolidBrush BrushPrimaryNavy = new(PrimaryNavy);
    private static readonly XSolidBrush BrushAccentBlue = new(AccentBlue);
    private static readonly XSolidBrush BrushSoftBg = new(SoftBg);
    private static readonly XSolidBrush BrushZebraBg = new(ZebraBg);
    private static readonly XSolidBrush BrushMutedText = new(MutedText);
    private static readonly XSolidBrush BrushBodyText = new(BodyText);
    private static readonly XSolidBrush BrushHeaderTag = new(XColor.FromArgb(147, 197, 253));
    private static readonly XSolidBrush BrushHeaderMeta = new(XColor.FromArgb(226, 232, 240));

    private static readonly XPen PenCardBorder = new(BorderSlate, 0.75);
    private static readonly XPen PenRowBorder = new(BorderSlate, 0.4);
    private static readonly XPen PenFooterBorder = new(BorderSlate, 0.5);

    private sealed class FontSet
    {
        public XFont Title { get; } = new("VinaSans", 15, XFontStyle.Bold);
        public XFont Subtitle { get; } = new("VinaSans", 9.5, XFontStyle.Regular);
        public XFont Section { get; } = new("VinaSans", 10, XFontStyle.Bold);
        public XFont KpiLabel { get; } = new("VinaSans", 8, XFontStyle.Regular);
        public XFont KpiValue { get; } = new("VinaSans", 12, XFontStyle.Bold);
        public XFont Th { get; } = new("VinaSans", 8.5, XFontStyle.Bold);
        public XFont Td { get; } = new("VinaSans", 8.2, XFontStyle.Regular);
        public XFont Foot { get; } = new("VinaSans", 7.8, XFontStyle.Regular);
    }

    private static readonly Lazy<FontSet> CachedFonts = new(() =>
    {
        VinaUnicodeFontResolver.EnsureRegistered();
        return new FontSet();
    });

    public static byte[] Generate(VinaPdfDocumentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        VinaUnicodeFontResolver.EnsureRegistered();

        using var doc = new PdfDocument();
        doc.Info.Title = request.Title;
        doc.Info.Author = request.SystemName;
        doc.Info.Creator = "VinaCore.Core.Pdf";

        var fonts = CachedFonts.Value;
        var fontTitle = fonts.Title;
        var fontSubtitle = fonts.Subtitle;
        var fontSection = fonts.Section;
        var fontKpiLabel = fonts.KpiLabel;
        var fontKpiValue = fonts.KpiValue;
        var fontTh = fonts.Th;
        var fontTd = fonts.Td;
        var fontFoot = fonts.Foot;

        const double margin = 32;
        var pages = new List<PdfPage>();
        XGraphics? activeGfx = null;

        (PdfPage page, XGraphics gfx, double contentWidth, double pageHeight) NewPage()
        {
            activeGfx?.Dispose();
            var page = doc.AddPage();
            page.Size = PdfSharpCore.PageSize.A4;
            page.Orientation = request.Landscape
                ? PdfSharpCore.PageOrientation.Landscape
                : PdfSharpCore.PageOrientation.Portrait;
            var gfx = XGraphics.FromPdfPage(page);
            pages.Add(page);
            activeGfx = gfx;
            return (page, gfx, page.Width.Point - (margin * 2), page.Height.Point);
        }

        var rowsTruncated = false;

        try
        {
            var current = NewPage();
            var y = margin;
            var contentW = current.contentWidth;
            var bottomLimit = current.pageHeight - 44;

            // Header Banner
            const double bannerH = 56;
            current.gfx.DrawRectangle(BrushPrimaryNavy, margin, y, contentW, bannerH);
            current.gfx.DrawRectangle(BrushAccentBlue, margin, y, 5, bannerH);
            current.gfx.DrawString(
                request.SystemName.ToUpperInvariant(),
                fontKpiLabel,
                BrushHeaderTag,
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
                BrushHeaderMeta,
                new XRect(margin + 14, y + 10, contentW - 24, 14),
                XStringFormats.TopRight);

            y += bannerH + 10;

            if (!string.IsNullOrWhiteSpace(request.Subtitle))
            {
                current.gfx.DrawString(
                    ClipText(current.gfx, request.Subtitle, fontSubtitle, contentW),
                    fontSubtitle,
                    BrushMutedText,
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
                        BrushBodyText,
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
                    current.gfx.DrawRectangle(PenCardBorder, BrushSoftBg, cx, y, cardW, cardH);
                    current.gfx.DrawString(
                        ClipText(current.gfx, kpi.Label, fontKpiLabel, cardW - 14),
                        fontKpiLabel,
                        BrushMutedText,
                        new XRect(cx + 7, y + 6, cardW - 14, 12),
                        XStringFormats.TopLeft);
                    current.gfx.DrawString(
                        ClipText(current.gfx, kpi.Value, fontKpiValue, cardW - 14),
                        fontKpiValue,
                        BrushPrimaryNavy,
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
                    g.DrawRectangle(BrushPrimaryNavy, margin, curY, contentW, headerH);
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

                var rowLimit = Math.Min(request.Rows.Count, MaxPdfRows);
                rowsTruncated = request.Rows.Count > MaxPdfRows;

                for (var r = 0; r < rowLimit; r++)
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
                            BrushPrimaryNavy,
                            new XRect(margin, y, contentW, 16),
                            XStringFormats.TopLeft);
                        y += 20;
                        DrawTableHeader(current.gfx, ref y);
                    }

                    var row = request.Rows[r];
                    var bgBrush = r % 2 == 1 ? BrushZebraBg : XBrushes.White;
                    current.gfx.DrawRectangle(PenRowBorder, bgBrush, margin, y, contentW, rowH);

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
                            BrushBodyText,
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

                var hasCenter = !string.IsNullOrWhiteSpace(request.SignOff.CenterRole);
                var colW = hasCenter ? contentW / 3 : contentW / 2;
                var rightX = hasCenter ? margin + (colW * 2) : margin + colW;

                current.gfx.DrawString(
                    dateText,
                    fontFoot,
                    BrushMutedText,
                    new XRect(rightX, y, colW, 13),
                    XStringFormats.TopCenter);
                y += 14;

                current.gfx.DrawString(
                    request.SignOff.LeftRole,
                    fontTh,
                    BrushPrimaryNavy,
                    new XRect(margin, y, colW, 15),
                    XStringFormats.TopCenter);
                if (hasCenter)
                {
                    current.gfx.DrawString(
                        request.SignOff.CenterRole!,
                        fontTh,
                        BrushPrimaryNavy,
                        new XRect(margin + colW, y, colW, 15),
                        XStringFormats.TopCenter);
                }
                current.gfx.DrawString(
                    request.SignOff.RightRole,
                    fontTh,
                    BrushPrimaryNavy,
                    new XRect(rightX, y, colW, 15),
                    XStringFormats.TopCenter);

                y += 42;
                current.gfx.DrawString(
                    request.SignOff.LeftName,
                    fontSubtitle,
                    BrushBodyText,
                    new XRect(margin, y, colW, 14),
                    XStringFormats.TopCenter);
                if (hasCenter)
                {
                    current.gfx.DrawString(
                        request.SignOff.CenterName ?? string.Empty,
                        fontSubtitle,
                        BrushBodyText,
                        new XRect(margin + colW, y, colW, 14),
                        XStringFormats.TopCenter);
                }
                current.gfx.DrawString(
                    request.SignOff.RightName,
                    fontSubtitle,
                    BrushBodyText,
                    new XRect(rightX, y, colW, 14),
                    XStringFormats.TopCenter);
            }

            activeGfx?.Dispose();
            activeGfx = null;

            // Page Footers
            var totalPages = pages.Count;
            var baseFootNote = string.IsNullOrWhiteSpace(request.FooterNote)
                ? $"{request.SystemName} • Chuẩn xuất bản PDF Unicode VinaCore"
                : request.FooterNote;
            var footNote = rowsTruncated ? $"{baseFootNote} • {TruncatedFooterNote}" : baseFootNote;

            for (var i = 0; i < totalPages; i++)
            {
                var p = pages[i];
                using var g = XGraphics.FromPdfPage(p, XGraphicsPdfPageOptions.Append);
                var pw = p.Width.Point - (margin * 2);
                var fy = p.Height.Point - 28;
                g.DrawLine(PenFooterBorder, margin, fy - 4, margin + pw, fy - 4);
                g.DrawString(
                    ClipText(g, footNote, fontFoot, pw - 90),
                    fontFoot,
                    BrushMutedText,
                    new XRect(margin, fy, pw - 90, 14),
                    XStringFormats.TopLeft);
                g.DrawString(
                    $"Trang {i + 1} / {totalPages}",
                    fontFoot,
                    BrushMutedText,
                    new XRect(margin, fy, pw, 14),
                    XStringFormats.TopRight);
            }
        }
        finally
        {
            activeGfx?.Dispose();
        }

        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    private static string ClipText(XGraphics gfx, string? text, XFont font, double maxWidth)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var clean = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (clean.Length == 0 || maxWidth <= 8) return clean;
        // Fast upper-bound check avoids MeasureString for short cells (~0.85em max glyph width)
        if (clean.Length * font.Size * 0.85 <= maxWidth)
        {
            return clean;
        }
        if (gfx.MeasureString(clean, font).Width <= maxWidth)
        {
            return clean;
        }

        const string ellipsis = "…";
        var lo = 1;
        var hi = clean.Length - 1;
        var best = 0;
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            var candidate = string.Concat(clean.AsSpan(0, mid), ellipsis);
            if (gfx.MeasureString(candidate, font).Width <= maxWidth)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return best > 0 ? string.Concat(clean.AsSpan(0, best), ellipsis) : ellipsis;
    }
}
