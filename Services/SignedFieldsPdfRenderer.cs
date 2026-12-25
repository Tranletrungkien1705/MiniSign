using PdfSharpCore;
using PdfSharpCore.Drawing;
using PdfSharpCore.Pdf;

namespace MiniSign.Services;

/// <summary>
/// Renders an A4 PDF and stamps DocumentSignatureField items (Signature/Initial/Date/Text/Stamp)
/// at exact PDF point coordinates converted from normalized PageNo, XRatio, YRatio, WidthRatio, HeightRatio.
/// </summary>
public static class SignedFieldsPdfRenderer
{
    public sealed record RenderField(
        string Id,
        string? RecipientId,
        string FieldType,
        int PageNo,
        double XRatio,
        double YRatio,
        double WidthRatio,
        double HeightRatio,
        string SignerRole,
        string SignerName,
        string Label,
        string? SignatureImageBase64,
        string? TextValue,
        string? CertSerial,
        string? SignedAtUtc);

    public static byte[] Render(
        string envelopeCode,
        string documentTitle,
        string documentType,
        int totalPages,
        string previewText,
        string certSubject,
        string certSerial,
        string tsaAuthority,
        string tsaSerial,
        string profileStandard,
        IReadOnlyList<RenderField> fields)
    {
        LowMemPdfWriter.EnsureFontResolver();
        using var doc = new PdfDocument();
        doc.Info.Title = documentTitle;
        doc.Info.Author = "VinaSign Enterprise PKI";

        var opts = new XPdfFontOptions(PdfFontEncoding.Unicode);
        var fHeader = new XFont(LowMemPdfWriter.FontFamilyName, 9.5, XFontStyle.Bold, opts);
        var fTitle = new XFont(LowMemPdfWriter.FontFamilyName, 13.0, XFontStyle.Bold, opts);
        var fBody = new XFont(LowMemPdfWriter.FontFamilyName, 9.5, XFontStyle.Regular, opts);
        var fSmall = new XFont(LowMemPdfWriter.FontFamilyName, 7.2, XFontStyle.Regular, opts);
        var fSmallBold = new XFont(LowMemPdfWriter.FontFamilyName, 7.5, XFontStyle.Bold, opts);
        var fBadge = new XFont(LowMemPdfWriter.FontFamilyName, 6.8, XFontStyle.Bold, opts);

        var pagesCount = Math.Max(1, Math.Max(totalPages, fields.Count > 0 ? fields.Max(f => f.PageNo) : 1));
        var bInk = new XSolidBrush(XColor.FromArgb(0x0F, 0x17, 0x2A));
        var bSlate = new XSolidBrush(XColor.FromArgb(0x47, 0x55, 0x69));
        var bBrand = new XSolidBrush(XColor.FromArgb(0x0F, 0x76, 0x6E));
        var bSoft = new XSolidBrush(XColor.FromArgb(0xF8, 0xFA, 0xFC));
        var bGreenSoft = new XSolidBrush(XColor.FromArgb(0xEC, 0xFD, 0xF5));
        var bGreenDark = new XSolidBrush(XColor.FromArgb(0x06, 0x5F, 0x46));
        var bRed = new XSolidBrush(XColor.FromArgb(0xDC, 0x26, 0x26));
        var bBlueSoft = new XSolidBrush(XColor.FromArgb(0xEF, 0xF6, 0xFF));
        var bBlue = new XSolidBrush(XColor.FromArgb(0x1D, 0x4E, 0xD8));

        var pBorder = new XPen(XColor.FromArgb(0xCB, 0xD5, 0xE1), 0.7);
        var pGreen = new XPen(XColor.FromArgb(0x05, 0x96, 0x69), 1.1);
        var pRed = new XPen(XColor.FromArgb(0xDC, 0x26, 0x26), 1.4);
        var pBlue = new XPen(XColor.FromArgb(0x25, 0x63, 0xEB), 1.0);

        for (var p = 1; p <= pagesCount; p++)
        {
            var page = doc.AddPage();
            page.Size = PageSize.A4;
            var pw = page.Width.Point;
            var ph = page.Height.Point;

            using var g = XGraphics.FromPdfPage(page);

            // Page header
            g.DrawRectangle(pBorder, bSoft, 36, 32, pw - 72, 62);
            g.DrawString("CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM", fHeader, bInk, new XRect(36, 40, pw - 72, 14), XStringFormats.TopCenter);
            g.DrawString("Độc lập - Tự do - Hạnh phúc", fSmall, bSlate, new XRect(36, 56, pw - 72, 12), XStringFormats.TopCenter);
            g.DrawString($"Hồ sơ: {envelopeCode}", fSmall, bSlate, new XRect(46, 74, 240, 12), XStringFormats.TopLeft);
            g.DrawString($"Trang {p}/{pagesCount}", fSmall, bSlate, new XRect(pw - 166, 74, 120, 12), XStringFormats.TopRight);

            if (p == 1)
            {
                g.DrawString(documentType.ToUpperInvariant(), fHeader, bBrand, new XRect(36, 108, pw - 72, 16), XStringFormats.TopCenter);
                g.DrawString(Truncate(g, documentTitle, fTitle, pw - 72), fTitle, bInk, new XRect(36, 126, pw - 72, 20), XStringFormats.TopCenter);
                g.DrawRectangle(pBorder, bSoft, 40, 156, pw - 80, 48);
                g.DrawString(Truncate(g, $"Chứng thư số: {certSubject} (Serial: {certSerial})", fSmallBold, pw - 96), fSmallBold, bInk, new XRect(48, 164, pw - 96, 12), XStringFormats.TopLeft);
                g.DrawString(Truncate(g, $"Chuẩn niêm phong: {profileStandard} · TSA: {tsaAuthority} ({tsaSerial})", fSmall, pw - 96), fSmall, bBrand, new XRect(48, 182, pw - 96, 12), XStringFormats.TopLeft);
            }

            // Document preview body lines
            var yBody = p == 1 ? 220.0 : 112.0;
            var bodyLines = WrapText(g, previewText, fBody, pw - 88, p == 1 ? 10 : 6);
            foreach (var ln in bodyLines)
            {
                g.DrawString(ln, fBody, bInk, new XRect(44, yBody, pw - 88, 14), XStringFormats.TopLeft);
                yBody += 15;
            }

            // Stamp fields placed on this page using exact PDF point coordinates from normalized ratios
            var pageFields = fields.Where(f => f.PageNo == p).ToList();
            foreach (var fld in pageFields)
            {
                var fx = Math.Clamp(fld.XRatio, 0.0, 0.95) * pw;
                var fy = Math.Clamp(fld.YRatio, 0.0, 0.95) * ph;
                var fw = Math.Max(36.0, Math.Min(pw - fx, Math.Clamp(fld.WidthRatio, 0.04, 0.9) * pw));
                var fh = Math.Max(20.0, Math.Min(ph - fy, Math.Clamp(fld.HeightRatio, 0.02, 0.5) * ph));
                var rect = new XRect(fx, fy, fw, fh);

                var ft = NormalizeType(fld.FieldType);
                if (ft == "Stamp")
                {
                    g.DrawRectangle(pRed, bSoft, rect);
                    var r = Math.Min(fw, fh) * 0.40;
                    var cx = fx + fw * 0.5;
                    var cy = fy + fh * 0.5;
                    g.DrawEllipse(pRed, cx - r, cy - r, r * 2, r * 2);
                    g.DrawEllipse(new XPen(XColor.FromArgb(0xDC, 0x26, 0x26), 0.7), cx - r * 0.78, cy - r * 0.78, r * 1.56, r * 1.56);
                    g.DrawString("ĐÃ ĐÓNG DẤU", fBadge, bRed, new XRect(fx + 2, cy - 10, fw - 4, 10), XStringFormats.TopCenter);
                    g.DrawString(Truncate(g, fld.SignerName, fBadge, fw - 8), fBadge, bRed, new XRect(fx + 4, cy + 2, fw - 8, 10), XStringFormats.TopCenter);
                }
                else if (ft == "Date")
                {
                    g.DrawRectangle(pBlue, bBlueSoft, rect);
                    var dateText = string.IsNullOrWhiteSpace(fld.TextValue)
                        ? $"Ngày ký: {DateTime.UtcNow.AddHours(7):dd/MM/yyyy HH:mm}"
                        : fld.TextValue;
                    g.DrawString(Truncate(g, dateText, fSmallBold, fw - 8), fSmallBold, bBlue, new XRect(fx + 4, fy + 4, fw - 8, fh - 8), XStringFormats.CenterLeft);
                }
                else if (ft == "Text")
                {
                    g.DrawRectangle(pBorder, bSoft, rect);
                    var txt = string.IsNullOrWhiteSpace(fld.TextValue) ? fld.Label : fld.TextValue;
                    g.DrawString(Truncate(g, txt, fSmall, fw - 8), fSmall, bInk, new XRect(fx + 4, fy + 4, fw - 8, fh - 8), XStringFormats.CenterLeft);
                }
                else if (ft == "Initial")
                {
                    g.DrawRectangle(pGreen, bGreenSoft, rect);
                    if (!TryDrawImage(g, fld.SignatureImageBase64, new XRect(fx + 3, fy + 3, fw - 6, fh - 15)))
                    {
                        var initials = BuildInitials(fld.SignerName);
                        g.DrawString($"✓ {initials}", fSmallBold, bGreenDark, new XRect(fx + 4, fy + 3, fw - 8, fh - 16), XStringFormats.Center);
                    }
                    g.DrawString(Truncate(g, fld.SignerRole, fBadge, fw - 6), fBadge, bSlate, new XRect(fx + 3, fy + fh - 12, fw - 6, 10), XStringFormats.TopCenter);
                }
                else
                {
                    // Signature + PAdES-LTV metadata
                    g.DrawRectangle(pGreen, bGreenSoft, rect);
                    g.DrawRectangle(bBrand, new XRect(fx, fy, fw, 12));
                    g.DrawString($"✓ {profileStandard} · CHỮ KÝ SỐ HỢP LỆ", fBadge, XBrushes.White, new XRect(fx + 3, fy + 2, fw - 6, 10), XStringFormats.TopLeft);

                    var imgBottom = fy + 14;
                    if (!string.IsNullOrWhiteSpace(fld.SignatureImageBase64))
                    {
                        var imgH = Math.Max(14.0, fh - 40);
                        if (TryDrawImage(g, fld.SignatureImageBase64, new XRect(fx + 4, fy + 14, fw - 8, imgH)))
                            imgBottom = fy + 15 + imgH;
                    }

                    var ty = Math.Min(fy + fh - 24, imgBottom);
                    g.DrawString(Truncate(g, $"Ký bởi: {fld.SignerName} ({fld.SignerRole})", fSmallBold, fw - 8), fSmallBold, bGreenDark, new XRect(fx + 4, ty, fw - 8, 10), XStringFormats.TopLeft);
                    if (ty + 11 <= fy + fh - 4)
                    {
                        var serialTxt = string.IsNullOrWhiteSpace(fld.CertSerial) ? certSerial : fld.CertSerial;
                        g.DrawString(Truncate(g, $"CTS: {serialTxt} · {DateTime.UtcNow.AddHours(7):dd/MM/yyyy}", fBadge, fw - 8), fBadge, bSlate, new XRect(fx + 4, ty + 11, fw - 8, 10), XStringFormats.TopLeft);
                    }
                }
            }

            // Footer
            g.DrawLine(pBorder, 36, ph - 32, pw - 36, ph - 32);
            g.DrawString($"MiniSign PAdES-LTV Coordinate Stamper · {tsaAuthority}", fSmall, bSlate, new XRect(36, ph - 26, pw - 160, 12), XStringFormats.TopLeft);
            g.DrawString($"Trang {p}/{pagesCount}", fSmall, bSlate, new XRect(pw - 120, ph - 26, 84, 12), XStringFormats.TopRight);
        }

        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    public static string NormalizeType(string? raw)
    {
        var t = (raw ?? "Signature").Trim();
        if (t.Equals("CompanyStamp", StringComparison.OrdinalIgnoreCase) || t.Equals("Stamp", StringComparison.OrdinalIgnoreCase) || t.Equals("TaxStamp", StringComparison.OrdinalIgnoreCase))
            return "Stamp";
        if (t.Equals("SignDate", StringComparison.OrdinalIgnoreCase) || t.Equals("Date", StringComparison.OrdinalIgnoreCase))
            return "Date";
        if (t.Equals("Initial", StringComparison.OrdinalIgnoreCase))
            return "Initial";
        if (t.Equals("Text", StringComparison.OrdinalIgnoreCase))
            return "Text";
        return "Signature";
    }

    private static string BuildInitials(string name)
    {
        var parts = (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "KY";
        return string.Concat(parts.Select(p => char.ToUpperInvariant(p[0])));
    }

    /// <summary>Chỉ PNG/JPEG được đưa vào bộ giải mã: ImageSharp 2.1.x treo khi đọc BigTIFF hỏng (CVE-2026-106116).</summary>
    internal static bool IsPngOrJpeg(ReadOnlySpan<byte> b)
        => b.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])
            || b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]);

    private static bool TryDrawImage(XGraphics g, string? rawBase64, XRect box)
    {
        if (string.IsNullOrWhiteSpace(rawBase64)) return false;
        try
        {
            var data = rawBase64.Trim();
            var idx = data.IndexOf(',');
            if (idx >= 0) data = data[(idx + 1)..];
            var bytes = Convert.FromBase64String(data);
            if (bytes.Length < 24 || bytes.Length > 2 * 1024 * 1024) return false;
            if (!IsPngOrJpeg(bytes)) return false;
            using var img = XImage.FromStream(() => new MemoryStream(bytes));
            if (img.PixelWidth <= 0 || img.PixelHeight <= 0) return false;
            var scale = Math.Min((box.Width - 2) / img.PixelWidth, (box.Height - 2) / img.PixelHeight);
            var dw = img.PixelWidth * scale;
            var dh = img.PixelHeight * scale;
            g.DrawImage(img, box.X + (box.Width - dw) / 2.0, box.Y + (box.Height - dh) / 2.0, dw, dh);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string Truncate(XGraphics g, string text, XFont font, double maxW)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (g.MeasureString(text, font).Width <= maxW) return text;
        var len = text.Length;
        while (len > 1 && g.MeasureString(text[..len] + "…", font).Width > maxW) len--;
        return len <= 1 ? text[..1] : text[..len] + "…";
    }

    private static List<string> WrapText(XGraphics g, string text, XFont font, double maxW, int maxLines)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        var words = text.Replace('\r', ' ').Replace('\n', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var cur = "";
        foreach (var w in words)
        {
            var cand = cur.Length == 0 ? w : $"{cur} {w}";
            if (g.MeasureString(cand, font).Width <= maxW) cur = cand;
            else
            {
                if (cur.Length > 0)
                {
                    list.Add(cur);
                    if (list.Count >= maxLines) return list;
                }
                cur = w;
            }
        }
        if (cur.Length > 0 && list.Count < maxLines) list.Add(cur);
        return list;
    }
}
