using PdfSharpCore;
using PdfSharpCore.Drawing;
using PdfSharpCore.Fonts;
using PdfSharpCore.Pdf;
using QRCoder;

namespace MiniSign.Services;

/// <summary>
/// Bộ dựng PDF thuần managed C# (PdfSharpCore + QRCoder vector, 0 MB native SkiaSharp) hỗ trợ đầy đủ Unicode tiếng Việt
/// qua font TrueType hệ thống (DejaVu Sans trên Linux Docker, Arial/Segoe trên Windows).
/// </summary>
public sealed class LowMemPdfWriter : IDisposable
{
    private static readonly object FontLock = new();
    private static bool _fontResolverInitialized;
    public const string FontFamilyName = "MiniSignViSans";

    private static readonly XColor Brand = XColor.FromArgb(0x0F, 0x76, 0x6E);
    private static readonly XColor BrandSoft = XColor.FromArgb(0xF0, 0xFD, 0xFA);
    private static readonly XColor Slate = XColor.FromArgb(0x47, 0x55, 0x69);
    private static readonly XColor Ink = XColor.FromArgb(0x0F, 0x17, 0x2A);
    private static readonly XColor Zebra = XColor.FromArgb(0xF8, 0xFA, 0xFC);
    private static readonly XColor Border = XColor.FromArgb(0xCB, 0xD5, 0xE1);

    private readonly PdfDocument _doc;
    private readonly PageOrientation _orientation;
    private readonly string _topLabel;
    private readonly string _title;
    private readonly string _subtitle;
    private readonly string _metaRight;
    private readonly string _footerLeft;

    private const double Margin = 28;
    private const double FooterHeight = 22;

    private readonly List<PdfPage> _pages = new();
    private XGraphics? _gfx;
    private double _y;
    private double _pageWidth;
    private double _pageHeight;
    private double _contentWidth;
    private double _bottomLimit;

    private readonly XFont _fTop;
    private readonly XFont _fTitle;
    private readonly XFont _fSub;
    private readonly XFont _fMeta;
    private readonly XFont _fSection;
    private readonly XFont _fTh;
    private readonly XFont _fTd;
    private readonly XFont _fTdBold;
    private readonly XFont _fLabel;
    private readonly XFont _fFooter;

    private readonly XBrush _bBrand = new XSolidBrush(Brand);
    private readonly XBrush _bBrandSoft = new XSolidBrush(BrandSoft);
    private readonly XBrush _bSlate = new XSolidBrush(Slate);
    private readonly XBrush _bInk = new XSolidBrush(Ink);
    private readonly XBrush _bWhite = XBrushes.White;
    private readonly XBrush _bZebra = new XSolidBrush(Zebra);
    private readonly XPen _pBrand = new XPen(Brand, 1.4);
    private readonly XPen _pBorder = new XPen(Border, 0.5);

    /// <summary>Khổ giấy theo số cột để chữ còn đọc được.</summary>
    public static PageSize SizeFor(int columns) => columns > 28 ? PageSize.A2 : columns > 14 ? PageSize.A3 : PageSize.A4;

    private readonly PageSize _size;

    public LowMemPdfWriter(string topLabel, string title, string subtitle, string metaRight, string footerLeft, bool landscape, PageSize size = PageSize.A4)
    {
        EnsureFontResolver();
        _size = size;
        _doc = new PdfDocument();
        _doc.Info.Title = title;
        _doc.Info.Author = "VinaSign Enterprise PKI";
        _orientation = landscape ? PageOrientation.Landscape : PageOrientation.Portrait;
        _topLabel = topLabel;
        _title = title;
        _subtitle = subtitle;
        _metaRight = metaRight;
        _footerLeft = footerLeft;

        var opts = new XPdfFontOptions(PdfFontEncoding.Unicode);
        _fTop = new XFont(FontFamilyName, 8.0, XFontStyle.Bold, opts);
        _fTitle = new XFont(FontFamilyName, 12.5, XFontStyle.Bold, opts);
        _fSub = new XFont(FontFamilyName, 8.2, XFontStyle.Regular, opts);
        _fMeta = new XFont(FontFamilyName, 8.0, XFontStyle.Regular, opts);
        _fSection = new XFont(FontFamilyName, 9.5, XFontStyle.Bold, opts);
        _fTh = new XFont(FontFamilyName, 7.6, XFontStyle.Bold, opts);
        _fTd = new XFont(FontFamilyName, 7.6, XFontStyle.Regular, opts);
        _fTdBold = new XFont(FontFamilyName, 7.6, XFontStyle.Bold, opts);
        _fLabel = new XFont(FontFamilyName, 7.2, XFontStyle.Regular, opts);
        _fFooter = new XFont(FontFamilyName, 7.4, XFontStyle.Regular, opts);

        StartNewPage();
    }

    public static void EnsureFontResolver()
    {
        if (_fontResolverInitialized) return;
        lock (FontLock)
        {
            if (_fontResolverInitialized) return;
            try
            {
                GlobalFontSettings.FontResolver = new SystemTrueTypeFontResolver();
            }
            catch (InvalidOperationException ex)
            {
                // FontResolver already settled in process
                Console.Error.WriteLine($"[MiniSign] FontResolver already initialized ({ex.GetType().Name})");
            }
            _fontResolverInitialized = true;
        }
    }

    private void StartNewPage()
    {
        _gfx?.Dispose();
        var page = _doc.AddPage();
        page.Size = _size;
        page.Orientation = _orientation;
        _pages.Add(page);

        _pageWidth = page.Width.Point;
        _pageHeight = page.Height.Point;
        _contentWidth = _pageWidth - 2 * Margin;
        _bottomLimit = _pageHeight - Margin - FooterHeight;

        _gfx = XGraphics.FromPdfPage(page);
        DrawHeader();
    }

    private void DrawHeader()
    {
        var g = _gfx!;
        double y = Margin;
        double rightW = 170;
        double leftW = _contentWidth - rightW - 10;

        g.DrawString(_topLabel, _fTop, _bBrand, new XRect(Margin, y, leftW, 12), XStringFormats.TopLeft);
        y += 12;
        g.DrawString(Truncate(g, _title, _fTitle, leftW), _fTitle, _bBrand, new XRect(Margin, y, leftW, 16), XStringFormats.TopLeft);
        y += 16;
        g.DrawString(Truncate(g, _subtitle, _fSub, leftW), _fSub, _bSlate, new XRect(Margin, y, leftW, 12), XStringFormats.TopLeft);

        g.DrawString(_metaRight, _fMeta, _bSlate, new XRect(Margin + leftW + 10, Margin + 12, rightW, 14), XStringFormats.TopRight);

        y = Math.Max(y + 15, Margin + 44);
        g.DrawLine(_pBrand, Margin, y, Margin + _contentWidth, y);
        _y = y + 10;
    }

    private void EnsureSpace(double needed)
    {
        if (_y + needed > _bottomLimit) StartNewPage();
    }

    public void AddSectionHeading(string text)
    {
        EnsureSpace(22);
        _gfx!.DrawString(text, _fSection, _bBrand, new XRect(Margin, _y, _contentWidth, 14), XStringFormats.TopLeft);
        _y += 16;
    }

    public void AddKpiRow(IReadOnlyList<(string Label, string Value)> items)
    {
        if (items.Count == 0) return;
        EnsureSpace(42);
        var g = _gfx!;
        double gap = 8;
        double w = (_contentWidth - gap * (items.Count - 1)) / items.Count;
        for (int i = 0; i < items.Count; i++)
        {
            double x = Margin + i * (w + gap);
            g.DrawRectangle(_pBorder, _bBrandSoft, x, _y, w, 34);
            g.DrawString(Truncate(g, items[i].Label, _fLabel, w - 10), _fLabel, _bSlate, new XRect(x + 6, _y + 4, w - 12, 10), XStringFormats.TopLeft);
            g.DrawString(Truncate(g, items[i].Value, _fSection, w - 10), _fSection, _bInk, new XRect(x + 6, _y + 16, w - 12, 14), XStringFormats.TopLeft);
        }
        _y += 42;
    }

    public void AddKeyValueGridWithQr(IReadOnlyList<(string Key, string Value)> pairs, string qrPayload, string qrCaption)
    {
        double qrSize = 68;
        EnsureSpace(Math.Max(pairs.Count * 16 + 10, qrSize + 24));
        var g = _gfx!;
        double gridWidth = _contentWidth - qrSize - 16;
        double colW = (gridWidth - 10) / 2;
        double startY = _y;

        for (int i = 0; i < pairs.Count; i += 2)
        {
            EnsureSpace(32);
            g = _gfx!;
            for (int c = 0; c < 2 && i + c < pairs.Count; c++)
            {
                double x = Margin + c * (colW + 10);
                var (k, v) = pairs[i + c];
                g.DrawRectangle(_pBorder, _bZebra, x, _y, colW, 28);
                g.DrawString(k, _fLabel, _bSlate, new XRect(x + 6, _y + 3, colW - 12, 10), XStringFormats.TopLeft);
                g.DrawString(Truncate(g, v, _fTdBold, colW - 12), _fTdBold, _bInk, new XRect(x + 6, _y + 14, colW - 12, 12), XStringFormats.TopLeft);
            }
            _y += 32;
        }

        double qrX = Margin + gridWidth + 12;
        DrawQrVector(g, qrPayload, qrX, startY, qrSize);
        g.DrawString(Truncate(g, qrCaption, _fLabel, qrSize + 8), _fLabel, _bSlate, new XRect(qrX - 4, startY + qrSize + 3, qrSize + 8, 10), XStringFormats.TopCenter);
        _y = Math.Max(_y + 4, startY + qrSize + 18);
    }

    public void AddKeyValueGrid(IReadOnlyList<(string Key, string Value)> pairs)
    {
        EnsureSpace(pairs.Count * 16 + 10);
        var g = _gfx!;
        double colW = (_contentWidth - 12) / 2;
        for (int i = 0; i < pairs.Count; i += 2)
        {
            EnsureSpace(32);
            g = _gfx!;
            for (int c = 0; c < 2 && i + c < pairs.Count; c++)
            {
                double x = Margin + c * (colW + 12);
                var (k, v) = pairs[i + c];
                g.DrawRectangle(_pBorder, _bZebra, x, _y, colW, 28);
                g.DrawString(k, _fLabel, _bSlate, new XRect(x + 6, _y + 3, colW - 12, 10), XStringFormats.TopLeft);
                g.DrawString(Truncate(g, v, _fTdBold, colW - 12), _fTdBold, _bInk, new XRect(x + 6, _y + 14, colW - 12, 12), XStringFormats.TopLeft);
            }
            _y += 32;
        }
        _y += 4;
    }

    public void AddNoteBox(string title, string body)
    {
        EnsureSpace(54);
        var g = _gfx!;
        var lines = WrapText(g, string.IsNullOrWhiteSpace(body) ? "Không có ghi chú bổ sung." : body, _fTd, _contentWidth - 16, 6);
        double h = 18 + lines.Count * 11 + 8;
        g.DrawRectangle(_pBorder, _bZebra, Margin, _y, _contentWidth, h);
        g.DrawString(title, _fTdBold, _bBrand, new XRect(Margin + 8, _y + 5, _contentWidth - 16, 11), XStringFormats.TopLeft);
        double ly = _y + 18;
        foreach (var line in lines)
        {
            g.DrawString(line, _fTd, _bInk, new XRect(Margin + 8, ly, _contentWidth - 16, 11), XStringFormats.TopLeft);
            ly += 11;
        }
        _y += h + 8;
    }

    public void AddSignatureRow(string leftTitle, string leftName, string rightTitle, string rightName)
    {
        EnsureSpace(66);
        var g = _gfx!;
        double half = _contentWidth / 2;
        g.DrawString(leftTitle, _fTdBold, _bInk, new XRect(Margin, _y + 8, half, 12), XStringFormats.TopCenter);
        g.DrawString("(Xác thực điện tử / PKI)", _fLabel, _bSlate, new XRect(Margin, _y + 20, half, 10), XStringFormats.TopCenter);
        g.DrawString(leftName, _fTd, _bInk, new XRect(Margin, _y + 52, half, 12), XStringFormats.TopCenter);

        g.DrawString(rightTitle, _fTdBold, _bInk, new XRect(Margin + half, _y + 8, half, 12), XStringFormats.TopCenter);
        g.DrawString("(Chứng nhận kiểm toán)", _fLabel, _bSlate, new XRect(Margin + half, _y + 20, half, 10), XStringFormats.TopCenter);
        g.DrawString(rightName, _fTd, _bInk, new XRect(Margin + half, _y + 52, half, 12), XStringFormats.TopCenter);
        _y += 68;
    }

    public void AddTable(IReadOnlyList<string> headers, IReadOnlyList<double> weightHints, IReadOnlyList<IReadOnlyList<string>> rows, string emptyText = "Không có dữ liệu.")
    {
        int colCount = headers.Count;
        if (colCount == 0) return;

        double totalWeight = weightHints.Count == colCount ? weightHints.Sum() : colCount;
        var colWidths = new double[colCount];
        for (int i = 0; i < colCount; i++)
        {
            double w = weightHints.Count == colCount ? weightHints[i] : 1.0;
            colWidths[i] = _contentWidth * (w / totalWeight);
        }
        // Cột ngắn cạnh cột dài vẫn phải đủ chỗ cho lề, nếu không bề rộng chữ thành số âm và không xuất được.
        double minWidth = Math.Min(30, _contentWidth / colCount);
        if (colWidths.Any(w => w < minWidth))
            for (int i = 0; i < colCount; i++)
                colWidths[i] = minWidth + (_contentWidth - minWidth * colCount) * (weightHints.Count == colCount ? weightHints[i] : 1.0) / totalWeight;

        void DrawTableHeader()
        {
            EnsureSpace(22);
            var g = _gfx!;
            double x = Margin;
            g.DrawRectangle(_bBrand, Margin, _y, _contentWidth, 20);
            for (int c = 0; c < colCount; c++)
            {
                g.DrawString(Truncate(g, headers[c], _fTh, colWidths[c] - 6), _fTh, _bWhite,
                    new XRect(x + 3, _y + 5, colWidths[c] - 6, 12), XStringFormats.TopLeft);
                x += colWidths[c];
            }
            _y += 20;
        }

        DrawTableHeader();

        if (rows.Count == 0)
        {
            EnsureSpace(24);
            var g = _gfx!;
            g.DrawRectangle(_pBorder, _bZebra, Margin, _y, _contentWidth, 22);
            g.DrawString(emptyText, _fTd, _bSlate, new XRect(Margin, _y + 6, _contentWidth, 12), XStringFormats.TopCenter);
            _y += 24;
            return;
        }

        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            var g = _gfx!;
            var wrappedCells = new List<List<string>>(colCount);
            int maxLines = 1;
            for (int c = 0; c < colCount; c++)
            {
                var val = c < row.Count ? row[c] : "";
                var lines = WrapText(g, val, _fTd, Math.Max(18, colWidths[c] - 6), 2);
                wrappedCells.Add(lines);
                if (lines.Count > maxLines) maxLines = lines.Count;
            }

            double rowH = Math.Max(18, maxLines * 10.5 + 6);
            if (_y + rowH > _bottomLimit)
            {
                StartNewPage();
                DrawTableHeader();
                g = _gfx!;
            }

            if (r % 2 == 1)
                g.DrawRectangle(_bZebra, Margin, _y, _contentWidth, rowH);

            double x = Margin;
            for (int c = 0; c < colCount; c++)
            {
                double cy = _y + 3.5;
                foreach (var line in wrappedCells[c])
                {
                    g.DrawString(line, _fTd, _bInk, new XRect(x + 3, cy, colWidths[c] - 6, 10.5), XStringFormats.TopLeft);
                    cy += 10.5;
                }
                x += colWidths[c];
            }
            g.DrawLine(_pBorder, Margin, _y + rowH, Margin + _contentWidth, _y + rowH);
            _y += rowH;
        }
        _y += 6;
    }

    public byte[] Finish()
    {
        _gfx?.Dispose();
        _gfx = null;

        int total = _pages.Count;
        for (int i = 0; i < total; i++)
        {
            var page = _pages[i];
            using var g = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
            double pw = page.Width.Point;
            double ph = page.Height.Point;
            double fy = ph - Margin - 12;
            g.DrawLine(_pBorder, Margin, fy - 4, pw - Margin, fy - 4);
            g.DrawString(_footerLeft, _fFooter, _bSlate, new XRect(Margin, fy, pw - 2 * Margin - 90, 12), XStringFormats.TopLeft);
            g.DrawString($"Trang {i + 1} / {total}", _fFooter, _bSlate, new XRect(pw - Margin - 90, fy, 90, 12), XStringFormats.TopRight);
        }

        using var ms = new MemoryStream();
        _doc.Save(ms, false);
        return ms.ToArray();
    }

    public void Dispose()
    {
        _gfx?.Dispose();
        _doc.Dispose();
    }

    private static void DrawQrVector(XGraphics g, string payload, double x, double y, double size)
    {
        g.DrawRectangle(new XPen(Border, 0.6), XBrushes.White, x, y, size, size);
        using var qrGen = new QRCodeGenerator();
        using var qrData = qrGen.CreateQrCode(string.IsNullOrWhiteSpace(payload) ? "MINISIGN" : payload, QRCodeGenerator.ECCLevel.M);
        var matrix = qrData.ModuleMatrix;
        int n = matrix.Count;
        double pad = 4;
        double cell = (size - 2 * pad) / n;
        var dark = new XSolidBrush(XColor.FromArgb(0x0F, 0x76, 0x6E));
        for (int r = 0; r < n; r++)
        {
            for (int c = 0; c < n; c++)
            {
                if (matrix[r][c])
                    g.DrawRectangle(dark, x + pad + c * cell, y + pad + r * cell, cell + 0.15, cell + 0.15);
            }
        }
    }

    private static string Truncate(XGraphics g, string text, XFont font, double maxWidth)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (g.MeasureString(text, font).Width <= maxWidth) return text;
        int len = text.Length;
        while (len > 1 && g.MeasureString(text[..len] + "…", font).Width > maxWidth) len--;
        return len <= 1 ? text[..1] : text[..len] + "…";
    }

    private static List<string> WrapText(XGraphics g, string text, XFont font, double maxWidth, int maxLines)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) { result.Add(""); return result; }
        var clean = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (g.MeasureString(clean, font).Width <= maxWidth) { result.Add(clean); return result; }

        var words = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var cur = "";
        foreach (var w in words)
        {
            var candidate = cur.Length == 0 ? w : $"{cur} {w}";
            if (g.MeasureString(candidate, font).Width <= maxWidth) cur = candidate;
            else
            {
                if (cur.Length > 0)
                {
                    result.Add(cur);
                    if (result.Count >= maxLines)
                    {
                        result[^1] = Truncate(g, result[^1] + " " + w, font, maxWidth);
                        return result;
                    }
                    cur = g.MeasureString(w, font).Width <= maxWidth ? w : Truncate(g, w, font, maxWidth);
                }
                else
                {
                    result.Add(Truncate(g, w, font, maxWidth));
                    if (result.Count >= maxLines) return result;
                    cur = "";
                }
            }
        }
        if (cur.Length > 0 && result.Count < maxLines) result.Add(cur);
        return result.Count == 0 ? new List<string> { "" } : result;
    }

    private sealed class SystemTrueTypeFontResolver : IFontResolver
    {
        private readonly byte[] _regular;
        private readonly byte[] _bold;
        private readonly byte[] _italic;

        public string DefaultFontName => FontFamilyName;

        public SystemTrueTypeFontResolver()
        {
            _regular = LoadFirstFont(
                "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
                "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
                @"C:\Windows\Fonts\arial.ttf",
                @"C:\Windows\Fonts\segoeui.ttf",
                @"C:\Windows\Fonts\tahoma.ttf");

            _bold = LoadFirstFontOrNull(
                "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
                "/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf",
                @"C:\Windows\Fonts\arialbd.ttf",
                @"C:\Windows\Fonts\segoeuib.ttf",
                @"C:\Windows\Fonts\tahomabd.ttf") ?? _regular;

            _italic = LoadFirstFontOrNull(
                "/usr/share/fonts/truetype/dejavu/DejaVuSans-Oblique.ttf",
                "/usr/share/fonts/truetype/liberation/LiberationSans-Italic.ttf",
                @"C:\Windows\Fonts\ariali.ttf",
                @"C:\Windows\Fonts\segoeuii.ttf") ?? _regular;
        }

        private static byte[] LoadFirstFont(params string[] paths) =>
            LoadFirstFontOrNull(paths) ?? throw new FileNotFoundException($"Không tìm thấy font TrueType Unicode tiếng Việt: {string.Join(", ", paths)}");

        private static byte[]? LoadFirstFontOrNull(params string[] paths)
        {
            foreach (var p in paths)
            {
                if (File.Exists(p)) return File.ReadAllBytes(p);
            }
            return null;
        }

        public byte[] GetFont(string faceName) => faceName switch
        {
            "ms-bold" => _bold,
            "ms-italic" => _italic,
            _ => _regular
        };

        public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic)
        {
            if (isBold) return new FontResolverInfo("ms-bold");
            if (isItalic) return new FontResolverInfo("ms-italic");
            return new FontResolverInfo("ms-regular");
        }
    }
}
