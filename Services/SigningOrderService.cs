using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniSign.Data;
using MiniSign.Models;

namespace MiniSign.Services;

public record RoutingRecipientInput(
    int RecipientId,
    string? Role,
    int RoutingOrder,
    string? SignerName = null,
    string? SignerEmail = null,
    string? RoleName = null,
    int? CertificateId = null);

public record EnvelopeFieldInput(
    int PageNumber,
    double X,
    double Y,
    double Width,
    double Height,
    string FieldType,
    string? RecipientId,
    string? Label,
    bool Required = true,
    string? SignerName = null,
    string? SignerRole = null,
    string? TextValue = null);

public record BulkSendRecipientRow(
    string? SignerName,
    string? SignerEmail,
    string? Role = null,
    string? DocName = null,
    int? CertificateId = null,
    Dictionary<string, string>? Fields = null);

public record BulkSendTemplateRequest(
    List<BulkSendRecipientRow>? Recipients = null,
    string? CsvText = null,
    string? RoutingMode = null,
    int? SlaHours = null,
    bool PublishImmediately = true,
    string? CreatedBy = null);

public record CreateTemplateRequest(
    string Code,
    string Name,
    string? Category,
    string? DocNamePattern,
    string ContentTemplate,
    string? DefaultRoutingMode,
    int SlaHours = 72,
    string? RolesJson = null,
    string? FieldsJson = null);

public interface ISigningOrderService
{
    Task<(bool ok, string msg, object? data)> GetRoutingOrderAsync(int envelopeId, CancellationToken ct = default);
    Task<(bool ok, string msg, object? data)> UpdateRoutingOrderAsync(int envelopeId, string? routingMode, List<RoutingRecipientInput> recipients, int? autoRemindHours = null, CancellationToken ct = default);
    Task<(bool ok, string msg, object? data)> GetFieldsAsync(int envelopeId, CancellationToken ct = default);
    Task<(bool ok, string msg, object? data)> SaveFieldsAsync(int envelopeId, List<EnvelopeFieldInput> fields, CancellationToken ct = default);
    Task<List<object>> GetTemplatesAsync(CancellationToken ct = default);
    Task<(bool ok, string msg, int id)> CreateTemplateAsync(CreateTemplateRequest req, CancellationToken ct = default);
    Task<(bool ok, string msg, object? data)> BulkSendFromTemplateAsync(int templateId, BulkSendTemplateRequest req, CancellationToken ct = default);
    Task<List<object>> GetBulkBatchesAsync(CancellationToken ct = default);
    Task<(bool ok, string msg, object? data)> RemindPendingSignersAsync(int envelopeId, string? channel = null, string? note = null, CancellationToken ct = default);
    Task<List<object>> GetRemindersAsync(int envelopeId, CancellationToken ct = default);
}

public class SigningOrderService(AppDbContext db) : ISigningOrderService
{
    private const double PageWidthPt = 595.0;
    private const double PageHeightPt = 842.0;

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private static readonly string[] RecipientPalette =
    [
        "#2563eb", // Blue
        "#059669", // Emerald
        "#d97706", // Amber
        "#7c3aed", // Violet
        "#dc2626", // Red
        "#0891b2"  // Cyan
    ];

    public static string NormalizeRecipientRole(string? role, string? roleName = null)
    {
        var r = (role ?? "").Trim();
        if (r.Equals("Approver", StringComparison.OrdinalIgnoreCase)) return "Approver";
        if (r.Equals("CC", StringComparison.OrdinalIgnoreCase)) return "CC";
        if (r.Equals("Signer", StringComparison.OrdinalIgnoreCase)) return "Signer";

        var rn = (roleName ?? "").Trim();
        if (rn.Equals("CC", StringComparison.OrdinalIgnoreCase) || rn.Contains("(CC)", StringComparison.OrdinalIgnoreCase))
            return "CC";
        if (rn.Contains("duyệt", StringComparison.OrdinalIgnoreCase) || rn.Contains("Approver", StringComparison.OrdinalIgnoreCase))
            return "Approver";
        return "Signer";
    }

    public static string NormalizeRoutingMode(string? mode)
        => string.Equals((mode ?? "").Trim(), "Parallel", StringComparison.OrdinalIgnoreCase)
            ? "Parallel"
            : "Sequential";

    public static string NormalizeFieldType(string? raw)
    {
        var t = (raw ?? "Signature").Trim();
        if (t.Equals("Initial", StringComparison.OrdinalIgnoreCase)) return "Initial";
        if (t.Equals("Date", StringComparison.OrdinalIgnoreCase) || t.Equals("SignDate", StringComparison.OrdinalIgnoreCase)) return "Date";
        if (t.Equals("Text", StringComparison.OrdinalIgnoreCase)) return "Text";
        if (t.Equals("TaxStamp", StringComparison.OrdinalIgnoreCase) || t.Equals("CompanyStamp", StringComparison.OrdinalIgnoreCase) || t.Equals("Stamp", StringComparison.OrdinalIgnoreCase))
            return "TaxStamp";
        return "Signature";
    }

    public static (bool ok, string msg) ValidateTurnGate(SignEnvelope env, EnvelopeSigner signer)
    {
        if (env.Status != EnvelopeStatus.Pending)
            return (false, "Hồ sơ không ở trạng thái chờ ký.");

        if (string.Equals(signer.Role, "CC", StringComparison.OrdinalIgnoreCase))
            return (false, "Người nhận bản sao (CC) chỉ theo dõi hồ sơ, không thực hiện ký.");

        var isParallel = string.Equals(env.RoutingMode, "Parallel", StringComparison.OrdinalIgnoreCase);
        if (!isParallel)
        {
            var myOrder = signer.RoutingOrder > 0 ? signer.RoutingOrder : signer.StepOrder;
            var blocker = env.Signers
                .Where(s => !string.Equals(s.Role, "CC", StringComparison.OrdinalIgnoreCase))
                .Where(s => (s.RoutingOrder > 0 ? s.RoutingOrder : s.StepOrder) < myOrder)
                .FirstOrDefault(s => s.Status != SignerStatus.Signed);

            if (blocker != null)
            {
                var blockerOrder = blocker.RoutingOrder > 0 ? blocker.RoutingOrder : blocker.StepOrder;
                return (false, $"Chưa đến lượt ký tuần tự: phải hoàn tất bước #{blockerOrder} ({blocker.SignerName}) trước bước #{myOrder}.");
            }
        }

        if (signer.Status != SignerStatus.Pending)
            return (false, "Chưa đến lượt ký hoặc đã xử lý.");

        return (true, string.Empty);
    }

    public static (bool allDone, string message) ApplyTurnProgression(SignEnvelope env, DateTime now)
    {
        var isParallel = string.Equals(env.RoutingMode, "Parallel", StringComparison.OrdinalIgnoreCase);
        foreach (var s in env.Signers)
        {
            if (s.RoutingOrder <= 0) s.RoutingOrder = Math.Max(1, s.StepOrder);
            if (string.IsNullOrWhiteSpace(s.Role)) s.Role = NormalizeRecipientRole(null, s.RoleName);
        }

        var actionable = env.Signers
            .Where(s => !string.Equals(s.Role, "CC", StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.RoutingOrder)
            .ThenBy(s => s.StepOrder)
            .ToList();

        if (actionable.Count > 0 && actionable.All(s => s.Status == SignerStatus.Signed))
        {
            foreach (var cc in env.Signers.Where(s => string.Equals(s.Role, "CC", StringComparison.OrdinalIgnoreCase) && s.Status == SignerStatus.Waiting))
                cc.Status = SignerStatus.Skipped;

            env.Status = EnvelopeStatus.Completed;
            env.WorkflowStage = WorkflowStage.Completed;
            env.CompletedAt ??= now;
            return (true, "Đã hoàn tất toàn bộ chữ ký trên hồ sơ.");
        }

        if (env.Status == EnvelopeStatus.Pending)
        {
            if (isParallel)
            {
                foreach (var s in actionable.Where(x => x.Status is SignerStatus.Waiting or SignerStatus.Pending))
                {
                    s.Status = SignerStatus.Pending;
                    s.ActivatedAt ??= now;
                    if (string.IsNullOrEmpty(s.OtpCode))
                        s.OtpCode = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
                    s.OtpExpiresAt ??= now.AddMinutes(15);
                }
            }
            else
            {
                var remaining = actionable
                    .Where(s => s.Status is SignerStatus.Waiting or SignerStatus.Pending)
                    .ToList();

                if (remaining.Count > 0)
                {
                    var minOrder = remaining.Min(s => s.RoutingOrder);
                    foreach (var s in remaining)
                    {
                        if (s.RoutingOrder == minOrder)
                        {
                            s.Status = SignerStatus.Pending;
                            s.ActivatedAt ??= now;
                            if (string.IsNullOrEmpty(s.OtpCode))
                                s.OtpCode = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
                            s.OtpExpiresAt ??= now.AddMinutes(15);
                        }
                        else
                        {
                            s.Status = SignerStatus.Waiting;
                        }
                    }
                }
            }

            var signedCount = actionable.Count(s => s.Status == SignerStatus.Signed);
            env.WorkflowStage = signedCount switch
            {
                0 => WorkflowStage.Sent,
                1 => WorkflowStage.Signer1Signed,
                _ => WorkflowStage.Signer2Signed
            };
        }

        var activeNames = string.Join(", ", actionable.Where(s => s.Status == SignerStatus.Pending).Select(s => s.SignerName));
        return (false, string.IsNullOrEmpty(activeNames)
            ? "Đã cập nhật trạng thái luồng ký."
            : $"Đã chuyển lượt ký sang: {activeNames}.");
    }

    public async Task<(bool ok, string msg, object? data)> GetRoutingOrderAsync(int envelopeId, CancellationToken ct = default)
    {
        var env = await db.SignEnvelopes.AsNoTracking()
            .Include(e => e.Signers.OrderBy(s => s.RoutingOrder).ThenBy(s => s.StepOrder))
            .ThenInclude(s => s.Certificate)
            .FirstOrDefaultAsync(e => e.Id == envelopeId, ct);

        if (env == null) return (false, "Không tìm thấy hồ sơ.", null);
        return (true, "OK", MapRoutingDto(env));
    }

    public async Task<(bool ok, string msg, object? data)> UpdateRoutingOrderAsync(
        int envelopeId,
        string? routingMode,
        List<RoutingRecipientInput> recipients,
        int? autoRemindHours = null,
        CancellationToken ct = default)
    {
        var env = await db.SignEnvelopes
            .Include(e => e.Signers)
            .ThenInclude(s => s.Certificate)
            .FirstOrDefaultAsync(e => e.Id == envelopeId, ct);

        if (env == null) return (false, "Không tìm thấy hồ sơ.", null);
        if (env.Status is EnvelopeStatus.Completed or EnvelopeStatus.Rejected or EnvelopeStatus.Expired)
            return (false, "Không thể đổi thứ tự ký cho hồ sơ đã kết thúc.", null);

        if (!string.IsNullOrWhiteSpace(routingMode))
            env.RoutingMode = NormalizeRoutingMode(routingMode);
        if (autoRemindHours.HasValue && autoRemindHours.Value > 0)
            env.AutoRemindHours = Math.Clamp(autoRemindHours.Value, 1, 720);

        if (recipients != null && recipients.Count > 0)
        {
            var signerMap = env.Signers.ToDictionary(s => s.Id);
            foreach (var r in recipients)
            {
                if (!signerMap.TryGetValue(r.RecipientId, out var signer))
                    return (false, $"Không tìm thấy người nhận #{r.RecipientId} trong hồ sơ.", null);

                var order = Math.Max(1, r.RoutingOrder);
                var normalizedRole = NormalizeRecipientRole(r.Role, r.RoleName ?? signer.RoleName);

                // Signed signers keep their signed status, but un-signed signers update role/order cleanly
                if (signer.Status != SignerStatus.Signed)
                {
                    signer.Role = normalizedRole;
                    signer.RoutingOrder = order;
                    signer.StepOrder = order;
                    if (!string.IsNullOrWhiteSpace(r.SignerName)) signer.SignerName = r.SignerName.Trim();
                    if (!string.IsNullOrWhiteSpace(r.SignerEmail)) signer.SignerEmail = r.SignerEmail.Trim();
                    if (!string.IsNullOrWhiteSpace(r.RoleName)) signer.RoleName = r.RoleName.Trim();
                    if (r.CertificateId is > 0) signer.CertificateId = r.CertificateId.Value;

                    if (string.Equals(normalizedRole, "CC", StringComparison.OrdinalIgnoreCase))
                        signer.Status = SignerStatus.Waiting;
                }
                else
                {
                    signer.RoutingOrder = order;
                    signer.Role = normalizedRole;
                }
            }
        }

        ApplyTurnProgression(env, DateTime.UtcNow);
        await db.SaveChangesAsync(ct);

        var reloaded = await db.SignEnvelopes.AsNoTracking()
            .Include(e => e.Signers.OrderBy(s => s.RoutingOrder).ThenBy(s => s.StepOrder))
            .ThenInclude(s => s.Certificate)
            .FirstAsync(e => e.Id == envelopeId, ct);

        return (true, $"Đã cập nhật luồng ký ({reloaded.RoutingMode}).", MapRoutingDto(reloaded));
    }

    public async Task<(bool ok, string msg, object? data)> GetFieldsAsync(int envelopeId, CancellationToken ct = default)
    {
        var env = await db.SignEnvelopes.AsNoTracking()
            .Include(e => e.Signers.OrderBy(s => s.RoutingOrder).ThenBy(s => s.StepOrder))
            .FirstOrDefaultAsync(e => e.Id == envelopeId, ct);
        if (env == null) return (false, "Không tìm thấy hồ sơ.", null);

        var fields = await db.EnvelopeFields.AsNoTracking()
            .Where(f => f.EnvelopeId == envelopeId)
            .OrderBy(f => f.PageNumber).ThenBy(f => f.Y).ThenBy(f => f.X)
            .ToListAsync(ct);

        var dtoFields = fields.Select(f => MapFieldDto(f, env.Signers)).ToList();
        return (true, "OK", new
        {
            envelopeId = env.Id,
            envelopeCode = env.Code,
            docName = env.DocName,
            canvasSpec = new { widthPt = PageWidthPt, heightPt = PageHeightPt, unit = "pt (A4 PDF)" },
            fields = dtoFields,
            recipients = env.Signers.Select((s, idx) => new
            {
                recipientId = s.Id.ToString(),
                s.Id,
                s.SignerName,
                s.SignerEmail,
                s.Role,
                s.RoleName,
                s.RoutingOrder,
                color = RecipientPalette[idx % RecipientPalette.Length]
            })
        });
    }

    public async Task<(bool ok, string msg, object? data)> SaveFieldsAsync(int envelopeId, List<EnvelopeFieldInput> fields, CancellationToken ct = default)
    {
        var env = await db.SignEnvelopes.AsNoTracking()
            .Include(e => e.Signers)
            .FirstOrDefaultAsync(e => e.Id == envelopeId, ct);
        if (env == null) return (false, "Không tìm thấy hồ sơ.", null);
        if (fields == null) return (false, "Danh sách tọa độ ô ký không hợp lệ.", null);

        var signerById = env.Signers.ToDictionary(s => s.Id.ToString(), StringComparer.OrdinalIgnoreCase);
        var now = DateTime.UtcNow;

        var newFields = new List<EnvelopeField>(fields.Count);
        foreach (var input in fields)
        {
            var fType = NormalizeFieldType(input.FieldType);
            var w = Math.Round(Math.Clamp(input.Width > 0 ? input.Width : DefaultWidthFor(fType), 36.0, 420.0), 1);
            var h = Math.Round(Math.Clamp(input.Height > 0 ? input.Height : DefaultHeightFor(fType), 22.0, 220.0), 1);
            var x = Math.Round(Math.Clamp(input.X, 0.0, Math.Max(0.0, PageWidthPt - w)), 1);
            var y = Math.Round(Math.Clamp(input.Y, 0.0, Math.Max(0.0, PageHeightPt - h)), 1);
            var page = Math.Clamp(input.PageNumber <= 0 ? 1 : input.PageNumber, 1, 50);

            var recId = input.RecipientId?.Trim();
            signerById.TryGetValue(recId ?? "", out var matchedSigner);

            newFields.Add(new EnvelopeField
            {
                OrgId = env.OrgId,
                EnvelopeId = env.Id,
                PageNumber = page,
                X = x,
                Y = y,
                Width = w,
                Height = h,
                FieldType = fType,
                RecipientId = recId,
                SignerName = !string.IsNullOrWhiteSpace(input.SignerName) ? input.SignerName.Trim() : matchedSigner?.SignerName,
                SignerRole = !string.IsNullOrWhiteSpace(input.SignerRole) ? input.SignerRole.Trim() : matchedSigner?.RoleName,
                Label = string.IsNullOrWhiteSpace(input.Label) ? DefaultLabelFor(fType) : input.Label.Trim(),
                Required = input.Required,
                TextValue = input.TextValue?.Trim(),
                UpdatedAtUtc = now
            });
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var existing = await db.EnvelopeFields.Where(f => f.EnvelopeId == envelopeId).ToListAsync(ct);
        if (existing.Count > 0) db.EnvelopeFields.RemoveRange(existing);
        if (newFields.Count > 0) db.EnvelopeFields.AddRange(newFields);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return (true, $"Đã lưu {newFields.Count} ô chữ ký trên PDF cho hồ sơ {env.Code}.", new
        {
            ok = true,
            envelopeId = env.Id,
            envelopeCode = env.Code,
            count = newFields.Count,
            fields = newFields.Select(f => MapFieldDto(f, env.Signers)).ToList()
        });
    }

    public async Task<List<object>> GetTemplatesAsync(CancellationToken ct = default)
    {
        var list = await db.SigningTemplates.AsNoTracking()
            .Where(t => t.IsActive)
            .OrderBy(t => t.Id)
            .ToListAsync(ct);

        return list.Select(t => (object)new
        {
            t.Id,
            t.Code,
            t.Name,
            t.Category,
            t.DocNamePattern,
            t.ContentTemplate,
            t.DefaultRoutingMode,
            t.SlaHours,
            roles = ParseTemplateRoles(t.RolesJson),
            fields = ParseTemplateFields(t.FieldsJson),
            t.CreatedAtUtc
        }).ToList();
    }

    public async Task<(bool ok, string msg, int id)> CreateTemplateAsync(CreateTemplateRequest req, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.ContentTemplate))
            return (false, "Cần tên mẫu và nội dung hợp đồng mẫu.", 0);

        var code = string.IsNullOrWhiteSpace(req.Code)
            ? $"TPL-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}"
            : req.Code.Trim().ToUpperInvariant();

        if (await db.SigningTemplates.AnyAsync(t => t.Code == code, ct))
            return (false, $"Mã mẫu '{code}' đã tồn tại.", 0);

        var tpl = new SigningTemplate
        {
            Code = code,
            Name = req.Name.Trim(),
            Category = string.IsNullOrWhiteSpace(req.Category) ? "Hợp đồng" : req.Category.Trim(),
            DocNamePattern = string.IsNullOrWhiteSpace(req.DocNamePattern) ? "HopDong_{{HoTen}}.pdf" : req.DocNamePattern.Trim(),
            ContentTemplate = req.ContentTemplate,
            DefaultRoutingMode = NormalizeRoutingMode(req.DefaultRoutingMode),
            SlaHours = req.SlaHours > 0 ? req.SlaHours : 72,
            RolesJson = string.IsNullOrWhiteSpace(req.RolesJson) ? "[]" : req.RolesJson,
            FieldsJson = string.IsNullOrWhiteSpace(req.FieldsJson) ? "[]" : req.FieldsJson,
            IsActive = true
        };
        db.SigningTemplates.Add(tpl);
        await db.SaveChangesAsync(ct);
        return (true, $"Đã tạo mẫu hợp đồng '{tpl.Name}'.", tpl.Id);
    }

    public async Task<(bool ok, string msg, object? data)> BulkSendFromTemplateAsync(int templateId, BulkSendTemplateRequest req, CancellationToken ct = default)
    {
        var tpl = await db.SigningTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == templateId && t.IsActive, ct);
        if (tpl == null) return (false, "Không tìm thấy mẫu hợp đồng trình ký.", null);

        var rows = new List<BulkSendRecipientRow>();
        if (req.Recipients != null && req.Recipients.Count > 0)
            rows.AddRange(req.Recipients);
        else if (!string.IsNullOrWhiteSpace(req.CsvText))
            rows.AddRange(ParseCsvRows(req.CsvText));

        if (rows.Count == 0)
            return (false, "Không có dòng người nhận hợp lệ (CSV hoặc danh sách recipients rỗng).", null);
        if (rows.Count > 200)
            return (false, "Giới hạn tối đa 200 hồ sơ trong một lô gửi hàng loạt.", null);

        var usableCerts = await db.Certificates.AsNoTracking()
            .Where(c => c.Status == CertStatus.Active && c.NotAfter >= DateTime.UtcNow.Date)
            .OrderBy(c => c.Id)
            .ToListAsync(ct);
        if (usableCerts.Count == 0)
            return (false, "Tổ chức chưa có chứng thư số RSA còn hiệu lực để gán cho người ký.", null);

        var defaultCertId = usableCerts[0].Id;
        var validCertIds = usableCerts.Select(c => c.Id).ToHashSet();
        var templateRoles = ParseTemplateRoles(tpl.RolesJson);
        var templateFields = ParseTemplateFields(tpl.FieldsJson);
        var routingMode = !string.IsNullOrWhiteSpace(req.RoutingMode) ? NormalizeRoutingMode(req.RoutingMode) : NormalizeRoutingMode(tpl.DefaultRoutingMode);
        var slaHours = req.SlaHours is > 0 ? req.SlaHours.Value : (tpl.SlaHours > 0 ? tpl.SlaHours : 72);
        var now = DateTime.UtcNow;

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var batch = new BulkSendBatch
        {
            BatchCode = $"BULK-{now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..5].ToUpperInvariant()}",
            TemplateId = tpl.Id,
            TemplateName = tpl.Name,
            RoutingMode = routingMode,
            TotalCount = rows.Count,
            CreatedBy = string.IsNullOrWhiteSpace(req.CreatedBy) ? "Operator" : req.CreatedBy.Trim(),
            CreatedAtUtc = now
        };
        db.BulkSendBatches.Add(batch);
        await db.SaveChangesAsync(ct);

        var createdSummaries = new List<object>();
        int successCount = 0;
        int failedCount = 0;

        for (int idx = 0; idx < rows.Count; idx++)
        {
            var row = rows[idx];
            var tokens = BuildTokenDict(row);
            var recName = (row.SignerName ?? tokens.GetValueOrDefault("hoten") ?? "").Trim();
            var recEmail = (row.SignerEmail ?? tokens.GetValueOrDefault("email") ?? "").Trim();

            if (string.IsNullOrWhiteSpace(recName))
            {
                failedCount++;
                var failTrack = new BulkSendEnvelope
                {
                    BatchId = batch.Id,
                    TemplateId = tpl.Id,
                    EnvelopeCode = "ERR",
                    DocName = "Thiếu tên người nhận",
                    RecipientName = "(Trống)",
                    RecipientEmail = recEmail,
                    RowIndex = idx + 1,
                    Status = "Failed",
                    ErrorMessage = "Thiếu họ tên người ký trong dòng CSV.",
                    DispatchedAtUtc = now
                };
                db.BulkSendEnvelopes.Add(failTrack);
                continue;
            }

            tokens.TryAdd("hoten", recName);
            tokens.TryAdd("email", recEmail);

            var docName = !string.IsNullOrWhiteSpace(row.DocName)
                ? row.DocName.Trim()
                : ApplyPlaceholders(tpl.DocNamePattern, tokens);
            var content = ApplyPlaceholders(tpl.ContentTemplate, tokens);
            var code = $"HS-{now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";

            var env = new SignEnvelope
            {
                Code = code,
                DocName = docName,
                Category = tpl.Category,
                RoutingMode = routingMode,
                Content = content,
                ContentHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant(),
                Status = req.PublishImmediately ? EnvelopeStatus.Pending : EnvelopeStatus.Draft,
                WorkflowStage = req.PublishImmediately ? WorkflowStage.Sent : WorkflowStage.Draft,
                SlaHours = slaHours,
                TemplateId = tpl.Id,
                BulkSendBatchId = batch.Id,
                SentAt = req.PublishImmediately ? now : null,
                ExpiresAt = req.PublishImmediately ? now.AddHours(slaHours) : null,
                CreatedAt = now
            };

            var signers = new List<EnvelopeSigner>();
            if (templateRoles.Count > 0)
            {
                for (int rIdx = 0; rIdx < templateRoles.Count; rIdx++)
                {
                    var tr = templateRoles[rIdx];
                    var sName = ApplyPlaceholders(tr.DefaultSignerName, tokens);
                    var sEmail = ApplyPlaceholders(tr.DefaultSignerEmail, tokens);
                    var isTargetRow = tr.DefaultSignerName.Contains("{{", StringComparison.Ordinal) ||
                                      string.Equals(tr.Role, "Signer", StringComparison.OrdinalIgnoreCase);

                    if (isTargetRow && tr.DefaultSignerName.Contains("{{", StringComparison.Ordinal))
                    {
                        sName = recName;
                        if (!string.IsNullOrWhiteSpace(recEmail)) sEmail = recEmail;
                    }

                    var certId = (isTargetRow && row.CertificateId is > 0 && validCertIds.Contains(row.CertificateId.Value))
                        ? row.CertificateId.Value
                        : (tr.CertificateId > 0 && validCertIds.Contains(tr.CertificateId) ? tr.CertificateId : defaultCertId);

                    var roleVal = isTargetRow && !string.IsNullOrWhiteSpace(row.Role)
                        ? NormalizeRecipientRole(row.Role, tr.RoleName)
                        : NormalizeRecipientRole(tr.Role, tr.RoleName);

                    signers.Add(new EnvelopeSigner
                    {
                        StepOrder = rIdx + 1,
                        RoutingOrder = tr.RoutingOrder > 0 ? tr.RoutingOrder : rIdx + 1,
                        Role = roleVal,
                        RoleName = string.IsNullOrWhiteSpace(tr.RoleName) ? roleVal : tr.RoleName,
                        SignerName = string.IsNullOrWhiteSpace(sName) ? recName : sName,
                        SignerEmail = sEmail,
                        AuthMethod = "EmailOTP",
                        CertificateId = certId,
                        OtpCode = RandomNumberGenerator.GetInt32(100000, 999999).ToString(),
                        OtpExpiresAt = now.AddMinutes(15),
                        Status = SignerStatus.Waiting
                    });
                }
            }
            else
            {
                var certId = row.CertificateId is > 0 && validCertIds.Contains(row.CertificateId.Value)
                    ? row.CertificateId.Value
                    : defaultCertId;
                var roleVal = NormalizeRecipientRole(row.Role);
                signers.Add(new EnvelopeSigner
                {
                    StepOrder = 1,
                    RoutingOrder = 1,
                    Role = roleVal,
                    RoleName = roleVal,
                    SignerName = recName,
                    SignerEmail = recEmail,
                    AuthMethod = "EmailOTP",
                    CertificateId = certId,
                    OtpCode = RandomNumberGenerator.GetInt32(100000, 999999).ToString(),
                    OtpExpiresAt = now.AddMinutes(15),
                    Status = SignerStatus.Waiting
                });
            }

            env.Signers = signers;
            if (req.PublishImmediately)
                ApplyTurnProgression(env, now);

            db.SignEnvelopes.Add(env);
            await db.SaveChangesAsync(ct);

            // Copy template field placements onto the newly created envelope
            if (templateFields.Count > 0)
            {
                var ordMap = env.Signers.ToDictionary(s => s.StepOrder.ToString());
                foreach (var tf in templateFields)
                {
                    ordMap.TryGetValue(tf.RecipientId ?? "", out var mappedSigner);
                    mappedSigner ??= env.Signers.FirstOrDefault(s => s.RoutingOrder.ToString() == tf.RecipientId) ?? env.Signers.FirstOrDefault();
                    db.EnvelopeFields.Add(new EnvelopeField
                    {
                        EnvelopeId = env.Id,
                        PageNumber = tf.PageNumber > 0 ? tf.PageNumber : 1,
                        X = tf.X,
                        Y = tf.Y,
                        Width = tf.Width > 0 ? tf.Width : 176,
                        Height = tf.Height > 0 ? tf.Height : 68,
                        FieldType = NormalizeFieldType(tf.FieldType),
                        RecipientId = mappedSigner?.Id.ToString(),
                        SignerName = mappedSigner?.SignerName,
                        SignerRole = mappedSigner?.RoleName,
                        Label = string.IsNullOrWhiteSpace(tf.Label) ? DefaultLabelFor(tf.FieldType) : tf.Label,
                        Required = tf.Required,
                        UpdatedAtUtc = now
                    });
                }
            }

            var track = new BulkSendEnvelope
            {
                BatchId = batch.Id,
                TemplateId = tpl.Id,
                EnvelopeId = env.Id,
                EnvelopeCode = env.Code,
                DocName = env.DocName,
                RecipientName = recName,
                RecipientEmail = recEmail,
                RowIndex = idx + 1,
                Status = req.PublishImmediately ? "Sent" : "Draft",
                DispatchedAtUtc = now
            };
            db.BulkSendEnvelopes.Add(track);
            successCount++;
            createdSummaries.Add(new
            {
                envelopeId = env.Id,
                envelopeCode = env.Code,
                docName = env.DocName,
                recipientName = recName,
                recipientEmail = recEmail,
                routingMode = env.RoutingMode,
                status = (int)env.Status,
                signerCount = env.Signers.Count
            });
        }

        batch.SuccessCount = successCount;
        batch.FailedCount = failedCount;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return (true, $"Đã phát hành hàng loạt {successCount}/{rows.Count} hồ sơ từ mẫu '{tpl.Name}'.", new
        {
            ok = true,
            batchId = batch.Id,
            batchCode = batch.BatchCode,
            templateId = tpl.Id,
            templateName = tpl.Name,
            routingMode = batch.RoutingMode,
            totalCount = batch.TotalCount,
            successCount = batch.SuccessCount,
            failedCount = batch.FailedCount,
            envelopes = createdSummaries
        });
    }

    public async Task<List<object>> GetBulkBatchesAsync(CancellationToken ct = default)
    {
        var batches = await db.BulkSendBatches.AsNoTracking()
            .Include(b => b.Items.OrderBy(i => i.RowIndex))
            .OrderByDescending(b => b.Id)
            .Take(25)
            .ToListAsync(ct);

        return batches.Select(b => (object)new
        {
            b.Id,
            b.BatchCode,
            b.TemplateId,
            b.TemplateName,
            b.RoutingMode,
            b.TotalCount,
            b.SuccessCount,
            b.FailedCount,
            b.CreatedBy,
            b.CreatedAtUtc,
            items = b.Items.Select(i => new
            {
                i.Id,
                i.EnvelopeId,
                i.EnvelopeCode,
                i.DocName,
                i.RecipientName,
                i.RecipientEmail,
                i.RowIndex,
                i.Status,
                i.ErrorMessage,
                i.DispatchedAtUtc
            })
        }).ToList();
    }

    public async Task<(bool ok, string msg, object? data)> RemindPendingSignersAsync(
        int envelopeId, string? channel = null, string? note = null, CancellationToken ct = default)
    {
        var env = await db.SignEnvelopes
            .Include(e => e.Signers.OrderBy(s => s.RoutingOrder).ThenBy(s => s.StepOrder))
            .FirstOrDefaultAsync(e => e.Id == envelopeId, ct);

        if (env == null) return (false, "Không tìm thấy hồ sơ.", null);
        if (env.Status != EnvelopeStatus.Pending)
            return (false, "Hồ sơ không ở trạng thái đang chờ ký.", null);

        var activeSigners = env.Signers
            .Where(s => s.Status == SignerStatus.Pending && !string.Equals(s.Role, "CC", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (activeSigners.Count == 0)
            return (false, "Không có người ký nào đang ở lượt chờ (Pending) cần nhắc.", null);

        var now = DateTime.UtcNow;
        var ch = string.IsNullOrWhiteSpace(channel) ? "Email" : channel.Trim();
        var logs = new List<SignerReminderLog>();

        foreach (var s in activeSigners)
        {
            s.LastRemindedAt = now;
            s.LastRemindedAtUtc = now;
            s.ReminderCount++;
            if (string.IsNullOrEmpty(s.OtpCode))
                s.OtpCode = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
            s.OtpExpiresAt = now.AddMinutes(15);

            var msgText = string.IsNullOrWhiteSpace(note)
                ? $"Nhắc ký hồ sơ {env.Code} ({env.DocName}) — Lượt #{s.RoutingOrder} ({s.RoleName})"
                : note.Trim();

            var log = new SignerReminderLog
            {
                OrgId = env.OrgId,
                EnvelopeId = env.Id,
                EnvelopeCode = env.Code,
                SignerId = s.Id,
                SignerName = s.SignerName,
                SignerEmail = s.SignerEmail,
                RoutingOrder = s.RoutingOrder,
                Channel = ch,
                Message = msgText,
                SentAtUtc = now
            };
            logs.Add(log);
            db.SignerReminderLogs.Add(log);
        }

        await db.SaveChangesAsync(ct);

        var names = string.Join(", ", activeSigners.Select(s => s.SignerName));
        return (true, $"Đã gửi thông báo nhắc ký ({ch}) tới: {names}.", new
        {
            ok = true,
            envelopeId = env.Id,
            envelopeCode = env.Code,
            remindedCount = activeSigners.Count,
            remindedAtUtc = now,
            signers = activeSigners.Select(s => new
            {
                s.Id,
                s.SignerName,
                s.SignerEmail,
                s.Role,
                s.RoutingOrder,
                s.ReminderCount,
                s.LastRemindedAtUtc
            }),
            reminders = logs.Select(l => new
            {
                l.Id,
                l.SignerId,
                l.SignerName,
                l.SignerEmail,
                l.RoutingOrder,
                l.Channel,
                l.Message,
                l.SentAtUtc
            })
        });
    }

    public async Task<List<object>> GetRemindersAsync(int envelopeId, CancellationToken ct = default)
    {
        var logs = await db.SignerReminderLogs.AsNoTracking()
            .Where(l => l.EnvelopeId == envelopeId)
            .OrderByDescending(l => l.SentAtUtc)
            .Take(50)
            .ToListAsync(ct);

        return logs.Select(l => (object)new
        {
            l.Id,
            l.EnvelopeId,
            l.EnvelopeCode,
            l.SignerId,
            l.SignerName,
            l.SignerEmail,
            l.RoutingOrder,
            l.Channel,
            l.Message,
            l.SentAtUtc
        }).ToList();
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static object MapRoutingDto(SignEnvelope env)
    {
        var signers = env.Signers
            .OrderBy(s => s.RoutingOrder > 0 ? s.RoutingOrder : s.StepOrder)
            .ThenBy(s => s.StepOrder)
            .ToList();

        return new
        {
            envelopeId = env.Id,
            envelopeCode = env.Code,
            docName = env.DocName,
            routingMode = string.IsNullOrWhiteSpace(env.RoutingMode) ? "Sequential" : env.RoutingMode,
            autoRemindHours = env.AutoRemindHours,
            status = (int)env.Status,
            statusText = Ui.Envelope(env.Status).text,
            recipients = signers.Select((s, idx) => new
            {
                recipientId = s.Id,
                id = s.Id,
                stepOrder = s.StepOrder,
                routingOrder = s.RoutingOrder > 0 ? s.RoutingOrder : s.StepOrder,
                role = string.IsNullOrWhiteSpace(s.Role) ? NormalizeRecipientRole(null, s.RoleName) : s.Role,
                roleName = s.RoleName,
                signerName = s.SignerName,
                signerEmail = s.SignerEmail,
                certificateId = s.CertificateId,
                certSerial = s.Certificate?.Serial,
                status = (int)s.Status,
                statusText = Ui.Signer(s.Status).text,
                statusCss = Ui.Signer(s.Status).css,
                lastRemindedAtUtc = s.LastRemindedAtUtc ?? s.LastRemindedAt,
                reminderCount = s.ReminderCount,
                signedAt = s.SignedAt,
                color = RecipientPalette[idx % RecipientPalette.Length]
            })
        };
    }

    private static object MapFieldDto(EnvelopeField f, ICollection<EnvelopeSigner> signers)
    {
        var ordered = signers.OrderBy(s => s.RoutingOrder > 0 ? s.RoutingOrder : s.StepOrder).ThenBy(s => s.StepOrder).ToList();
        var idx = ordered.FindIndex(s => s.Id.ToString() == f.RecipientId);
        var color = idx >= 0 ? RecipientPalette[idx % RecipientPalette.Length] : RecipientPalette[0];

        return new
        {
            f.Id,
            f.EnvelopeId,
            f.PageNumber,
            f.X,
            f.Y,
            f.Width,
            f.Height,
            xRatio = Math.Round(f.X / PageWidthPt, 4),
            yRatio = Math.Round(f.Y / PageHeightPt, 4),
            widthRatio = Math.Round(f.Width / PageWidthPt, 4),
            heightRatio = Math.Round(f.Height / PageHeightPt, 4),
            f.FieldType,
            f.RecipientId,
            f.SignerName,
            f.SignerRole,
            f.Label,
            f.Required,
            f.TextValue,
            color,
            f.UpdatedAtUtc
        };
    }

    private static double DefaultWidthFor(string fieldType) => fieldType switch
    {
        "TaxStamp" => 114.0,
        "Date" => 132.0,
        "Text" => 168.0,
        "Initial" => 88.0,
        _ => 176.0
    };

    private static double DefaultHeightFor(string fieldType) => fieldType switch
    {
        "TaxStamp" => 90.0,
        "Date" => 36.0,
        "Text" => 34.0,
        "Initial" => 44.0,
        _ => 68.0
    };

    private static string DefaultLabelFor(string fieldType) => fieldType switch
    {
        "TaxStamp" => "Con dấu Thuế / Pháp nhân",
        "Date" => "Ngày ký xác nhận",
        "Text" => "Thông tin bổ sung",
        "Initial" => "Chữ ký nháy",
        _ => "Chữ ký số"
    };

    private sealed record TemplateRoleDef(int RoutingOrder, string Role, string RoleName, string DefaultSignerName, string DefaultSignerEmail, int CertificateId);
    private sealed record TemplateFieldDef(int PageNumber, double X, double Y, double Width, double Height, string FieldType, string? RecipientId, string? Label, bool Required);

    private static List<TemplateRoleDef> ParseTemplateRoles(string json)
    {
        try { return JsonSerializer.Deserialize<List<TemplateRoleDef>>(json, JsonOpts) ?? []; }
        catch { return []; }
    }

    private static List<TemplateFieldDef> ParseTemplateFields(string json)
    {
        try { return JsonSerializer.Deserialize<List<TemplateFieldDef>>(json, JsonOpts) ?? []; }
        catch { return []; }
    }

    private static Dictionary<string, string> BuildTokenDict(BulkSendRecipientRow row)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (row.Fields != null)
        {
            foreach (var kv in row.Fields)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key))
                    dict[kv.Key.Trim()] = kv.Value ?? "";
            }
        }
        if (!string.IsNullOrWhiteSpace(row.SignerName)) dict["HoTen"] = row.SignerName.Trim();
        if (!string.IsNullOrWhiteSpace(row.SignerEmail)) dict["Email"] = row.SignerEmail.Trim();
        if (!string.IsNullOrWhiteSpace(row.Role)) dict["Role"] = row.Role.Trim();
        return dict;
    }

    private static string ApplyPlaceholders(string template, Dictionary<string, string> tokens)
    {
        if (string.IsNullOrEmpty(template)) return "";
        var result = template;
        foreach (var kv in tokens)
            result = result.Replace("{{" + kv.Key + "}}", kv.Value ?? "", StringComparison.OrdinalIgnoreCase);
        return result;
    }

    public static List<BulkSendRecipientRow> ParseCsvRows(string csvText)
    {
        var lines = (csvText ?? "")
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();

        if (lines.Count < 2) return [];
        var headers = SplitCsvLine(lines[0]).Select(h => h.Trim()).ToList();
        var rows = new List<BulkSendRecipientRow>();

        for (int i = 1; i < lines.Count; i++)
        {
            var cols = SplitCsvLine(lines[i]);
            if (cols.All(string.IsNullOrWhiteSpace)) continue;

            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int c = 0; c < headers.Count && c < cols.Count; c++)
                dict[headers[c]] = cols[c].Trim();

            var name = dict.GetValueOrDefault("SignerName")
                ?? dict.GetValueOrDefault("HoTen")
                ?? dict.GetValueOrDefault("Name")
                ?? dict.GetValueOrDefault("FullName")
                ?? cols.ElementAtOrDefault(0)
                ?? "";
            var email = dict.GetValueOrDefault("SignerEmail")
                ?? dict.GetValueOrDefault("Email")
                ?? cols.ElementAtOrDefault(1)
                ?? "";
            var role = dict.GetValueOrDefault("Role")
                ?? dict.GetValueOrDefault("VaiTro")
                ?? "Signer";
            var docName = dict.GetValueOrDefault("DocName")
                ?? dict.GetValueOrDefault("TenTaiLieu");

            int? certId = null;
            if (int.TryParse(dict.GetValueOrDefault("CertificateId"), out var cid) && cid > 0)
                certId = cid;

            rows.Add(new BulkSendRecipientRow(name.Trim(), email.Trim(), role.Trim(), docName, certId, dict));
        }
        return rows;
    }

    private static List<string> SplitCsvLine(string line)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else inQuotes = !inQuotes;
            }
            else if (ch == ',' && !inQuotes)
            {
                result.Add(sb.ToString());
                sb.Clear();
            }
            else sb.Append(ch);
        }
        result.Add(sb.ToString());
        return result;
    }
}
