using ClosedXML.Excel;

namespace VinaCore.Core.Excel;

public enum VinaExcelFormat
{
    Text = 0,
    Integer = 1,
    CurrencyVnd = 2,
    Decimal = 3,
    Percent = 4,
    Date = 5,
    DateTime = 6
}

public sealed record VinaExcelColumn(
    string Header,
    VinaExcelFormat Format = VinaExcelFormat.Text,
    double? Width = null);

public sealed record VinaExcelSheet(
    string Name,
    IReadOnlyList<VinaExcelColumn> Columns,
    IReadOnlyList<IReadOnlyList<object?>> Rows,
    string? Title = null,
    string? Subtitle = null);

public static class VinaExcelWriter
{
    private static readonly XLColor NavyHeader = XLColor.FromHtml("#0F172A");
    private static readonly XLColor ZebraFill = XLColor.FromHtml("#F8FAFC");
    private static readonly XLColor BorderColor = XLColor.FromHtml("#CBD5E1");

    public static byte[] GenerateSingleSheet(
        string sheetName,
        IReadOnlyList<VinaExcelColumn> columns,
        IReadOnlyList<IReadOnlyList<object?>> rows,
        string? title = null,
        string? subtitle = null)
    {
        return GenerateMultiSheet([new VinaExcelSheet(sheetName, columns, rows, title, subtitle)]);
    }

    public static byte[] GenerateMultiSheet(IEnumerable<VinaExcelSheet> sheets)
    {
        ArgumentNullException.ThrowIfNull(sheets);

        using var wb = new XLWorkbook();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var sheet in sheets)
        {
            var safeName = SanitizeSheetName(sheet.Name, usedNames);
            var ws = wb.Worksheets.Add(safeName);
            var colCount = Math.Max(1, sheet.Columns.Count);
            var currentRow = 1;

            if (!string.IsNullOrWhiteSpace(sheet.Title))
            {
                ws.Cell(currentRow, 1).Value = sheet.Title;
                var titleRange = ws.Range(currentRow, 1, currentRow, colCount);
                titleRange.Merge();
                titleRange.Style.Font.Bold = true;
                titleRange.Style.Font.FontSize = 13;
                titleRange.Style.Font.FontColor = NavyHeader;
                ws.Row(currentRow).Height = 24;
                currentRow++;
            }

            if (!string.IsNullOrWhiteSpace(sheet.Subtitle))
            {
                ws.Cell(currentRow, 1).Value = sheet.Subtitle;
                var subRange = ws.Range(currentRow, 1, currentRow, colCount);
                subRange.Merge();
                subRange.Style.Font.Italic = true;
                subRange.Style.Font.FontSize = 9.5;
                subRange.Style.Font.FontColor = XLColor.FromHtml("#475569");
                currentRow++;
            }

            if (currentRow > 1)
            {
                currentRow++;
            }

            var headerRow = currentRow;
            for (var c = 0; c < sheet.Columns.Count; c++)
            {
                var cell = ws.Cell(headerRow, c + 1);
                cell.Value = sheet.Columns[c].Header;
                cell.Style.Font.Bold = true;
                cell.Style.Font.FontColor = XLColor.White;
                cell.Style.Fill.BackgroundColor = NavyHeader;
                cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                cell.Style.Alignment.Horizontal = IsNumericFormat(sheet.Columns[c].Format)
                    ? XLAlignmentHorizontalValues.Right
                    : XLAlignmentHorizontalValues.Left;
                cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                cell.Style.Border.OutsideBorderColor = BorderColor;
            }
            ws.Row(headerRow).Height = 24;
            ws.SheetView.FreezeRows(headerRow);

            currentRow++;
            for (var r = 0; r < sheet.Rows.Count; r++)
            {
                var dataRow = sheet.Rows[r];
                var isZebra = r % 2 == 1;
                for (var c = 0; c < sheet.Columns.Count; c++)
                {
                    var colDef = sheet.Columns[c];
                    var cell = ws.Cell(currentRow, c + 1);
                    var raw = c < dataRow.Count ? dataRow[c] : null;
                    AssignFormattedValue(cell, raw, colDef.Format);

                    if (isZebra)
                    {
                        cell.Style.Fill.BackgroundColor = ZebraFill;
                    }
                    cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                    cell.Style.Border.OutsideBorderColor = BorderColor;
                    cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                }
                currentRow++;
            }

            for (var c = 0; c < sheet.Columns.Count; c++)
            {
                var col = ws.Column(c + 1);
                if (sheet.Columns[c].Width.HasValue)
                {
                    col.Width = sheet.Columns[c].Width!.Value;
                }
                else
                {
                    col.AdjustToContents(1, Math.Max(headerRow, currentRow - 1));
                    col.Width = Math.Clamp(col.Width + 3, 12, 54);
                }
            }
        }

        if (wb.Worksheets.Count == 0)
        {
            wb.Worksheets.Add("DuLieu");
        }

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static bool IsNumericFormat(VinaExcelFormat fmt) =>
        fmt is VinaExcelFormat.Integer or VinaExcelFormat.CurrencyVnd or VinaExcelFormat.Decimal or VinaExcelFormat.Percent;

    private static void AssignFormattedValue(IXLCell cell, object? raw, VinaExcelFormat fmt)
    {
        if (raw is null)
        {
            cell.Value = string.Empty;
            return;
        }

        switch (fmt)
        {
            case VinaExcelFormat.Integer:
                if (TryToDouble(raw, out var iVal))
                {
                    cell.Value = Math.Round(iVal, 0);
                    cell.Style.NumberFormat.Format = "#,##0";
                    cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                    return;
                }
                break;

            case VinaExcelFormat.CurrencyVnd:
                if (TryToDouble(raw, out var cVal))
                {
                    cell.Value = cVal;
                    cell.Style.NumberFormat.Format = "#,##0 \"₫\"";
                    cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                    return;
                }
                break;

            case VinaExcelFormat.Decimal:
                if (TryToDouble(raw, out var dVal))
                {
                    cell.Value = dVal;
                    cell.Style.NumberFormat.Format = "#,##0.00";
                    cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                    return;
                }
                break;

            case VinaExcelFormat.Percent:
                if (TryToDouble(raw, out var pVal))
                {
                    cell.Value = pVal;
                    cell.Style.NumberFormat.Format = "0.00%";
                    cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                    return;
                }
                break;

            case VinaExcelFormat.Date:
                if (TryToDateTime(raw, out var dt))
                {
                    cell.Value = dt;
                    cell.Style.DateFormat.Format = "dd/MM/yyyy";
                    cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    return;
                }
                break;

            case VinaExcelFormat.DateTime:
                if (TryToDateTime(raw, out var dtm))
                {
                    cell.Value = dtm;
                    cell.Style.DateFormat.Format = "dd/MM/yyyy HH:mm";
                    cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    return;
                }
                break;
        }

        cell.Value = raw.ToString() ?? string.Empty;
    }

    private static bool TryToDouble(object raw, out double result)
    {
        switch (raw)
        {
            case double d: result = d; return true;
            case decimal m: result = (double)m; return true;
            case float f: result = f; return true;
            case int i: result = i; return true;
            case long l: result = l; return true;
            default:
                return double.TryParse(raw.ToString(), out result);
        }
    }

    private static bool TryToDateTime(object raw, out DateTime result)
    {
        switch (raw)
        {
            case DateTime dt: result = dt; return true;
            case DateTimeOffset dto: result = dto.UtcDateTime; return true;
            default:
                return DateTime.TryParse(raw.ToString(), out result);
        }
    }

    private static string SanitizeSheetName(string name, HashSet<string> usedNames)
    {
        var invalid = new[] { '[', ']', '*', '?', '/', '\\', ':' };
        var cleaned = new string((string.IsNullOrWhiteSpace(name) ? "Sheet" : name)
            .Select(ch => invalid.Contains(ch) ? '_' : ch)
            .ToArray()).Trim();
        if (cleaned.Length == 0) cleaned = "Sheet";
        if (cleaned.Length > 31) cleaned = cleaned[..31];

        var candidate = cleaned;
        var idx = 1;
        while (!usedNames.Add(candidate))
        {
            var suffix = $"_{idx++}";
            var prefixLen = Math.Min(cleaned.Length, 31 - suffix.Length);
            candidate = $"{cleaned[..prefixLen]}{suffix}";
        }
        return candidate;
    }
}
