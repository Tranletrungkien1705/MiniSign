using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniSign.Data;
using MiniSign.Models;

namespace MiniSign.Services;

public record SignResult(bool ok, string msg, string? hash, string? signature, string? serial, string? algo);
public record VerifyResult(bool valid, string msg, string? subject, string? serial, DateTime? signedAt, string? certStatus = null, string? verdictCode = null);
public record SignDash(int Certs, int Active, int Signs, List<Certificate> RecentCerts, List<SignLog> RecentSigns);
public record CreateSignerInput(string SignerName, string SignerEmail, int CertificateId, string? RoleName = null, string? AuthMethod = null);
public record BulkSignItemResult(int EnvelopeId, string Code, bool Ok, string Msg);
public record BulkSignResult(bool Ok, string Msg, int SignedCount, int FailedCount, List<BulkSignItemResult> Results);

public interface ISignService
{
    Task<List<Certificate>> CertsAsync();
    Task<Certificate?> GetCertAsync(int id);
    Task<Certificate?> GetBySerialAsync(string serial);
    Task<(bool ok, string msg, int id)> CreateCertAsync(string subject, int years);
    Task<(bool ok, string msg, int id)> CreateCertAsync(string subject, int years, string? providerName, string? taxCode, int keySize, string? sealImageUrl = null);
    Task<(bool ok, string msg)> UpdateCertAsync(int id, string subject, string? providerName, string? taxCode, DateTime? notAfter, string? sealImageUrl = null, bool updateSealImage = false);
    Task<(bool ok, string msg)> DeleteCertAsync(int id);
    Task<(bool ok, string msg)> RevokeAsync(int id);
    Task<(bool ok, string msg)> RevokeAsync(int id, string? reasonCode, string? note);
    Task<(bool ok, string msg)> RenewCertAsync(int id, int years);
    Task<object> CertMonitorAsync();

    Task<SignResult> SignAsync(int certId, string docName, string content);
    Task<VerifyResult> VerifyAsync(string serial, string content, string signatureB64);
    Task<object> VerifyPublicAsync(string? query, string? documentHash, string? envelopeCode, string? serial, string? content, string? signatureB64);
    Task<List<SignLog>> SignLogsAsync(int? certId);

    Task<List<SignEnvelope>> EnvelopesAsync();
    Task<SignEnvelope?> GetEnvelopeAsync(int id);
    Task<(bool ok, string msg, int id)> CreateEnvelopeAsync(string docName, string content, List<CreateSignerInput> signers);
    Task<(bool ok, string msg, int id)> CreateEnvelopeAsync(string docName, string content, List<CreateSignerInput> signers, bool isDraft, string? category, string? routingMode, int slaHours);
    Task<(bool ok, string msg)> UpdateEnvelopeAsync(int id, string docName, string content, string? category, string? routingMode, int? slaHours, List<CreateSignerInput>? signers);
    Task<(bool ok, string msg)> PublishEnvelopeAsync(int id);
    Task<(bool ok, string msg)> DeleteEnvelopeAsync(int id);
    Task<(bool ok, string msg)> RemindEnvelopeAsync(int id);
    Task<int> ExpireOverdueEnvelopesAsync();

    Task<(bool ok, string msg, string? otp, DateTime? expiresAt, string? maskedEmail)> SendSignerOtpAsync(int envelopeId, int signerId);
    Task<(bool ok, string msg)> SignEnvelopeStepAsync(int envelopeId, int signerId, string otp);
    Task<(bool ok, string msg)> SignEnvelopeStepWithCertAsync(int envelopeId, int signerId, int? certificateId, string? confirmPin);
    Task<(bool ok, string msg)> RejectEnvelopeStepAsync(int envelopeId, int signerId, string? reason);
    Task<BulkSignResult> BulkSignAsync(List<int> envelopeIds, int certificateId, string? confirmPin);

    Task<List<SignerContact>> ContactsAsync();
    Task<(bool ok, string msg, int id)> CreateContactAsync(SignerContact contact);
    Task<(bool ok, string msg)> UpdateContactAsync(int id, SignerContact contact);
    Task<(bool ok, string msg)> DeleteContactAsync(int id);

    Task<List<Org>> OrgsAsync();
    Task<(bool ok, string msg, Org? org)> CreateOrgAsync(Org o);
    Task<(bool ok, string msg, Org? org)> UpdateOrgAsync(Guid id, Org o);
    Task<(bool ok, string msg)> DeleteOrgAsync(Guid id);
    Task<(bool ok, string msg, Org? org)> RotateOrgKeyAsync(Guid id);

    Task<SignDash> DashboardAsync();
    Task<object> SigningSlaBiAsync();

    string Sha256Hex(string content);
}

public class SignService(AppDbContext db) : ISignService
{
    public static int NormalizePageSize(int? size) => size is 15 or 25 or 50 ? size.Value : 15;

    public static PagedResult<T> Paginate<T>(IReadOnlyList<T> all, int page, int pageSize)
    {
        var ps = NormalizePageSize(pageSize);
        var total = all.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps));
        var p = Math.Clamp(page, 1, totalPages);
        var items = all.Skip((p - 1) * ps).Take(ps).ToList();
        return new PagedResult<T>(items, total, p, ps, totalPages);
    }

    public Task<List<Certificate>> CertsAsync() => db.Certificates.AsNoTracking().OrderByDescending(c => c.Id).ToListAsync();
    public Task<Certificate?> GetCertAsync(int id) => db.Certificates.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
    public Task<Certificate?> GetBySerialAsync(string serial) =>
        db.Certificates.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(c => c.Serial == serial);

    public Task<(bool ok, string msg, int id)> CreateCertAsync(string subject, int years)
        => CreateCertAsync(subject, years, "Internal PKI", null, 2048, null);

    public async Task<(bool ok, string msg, int id)> CreateCertAsync(string subject, int years, string? providerName, string? taxCode, int keySize, string? sealImageUrl = null)
    {
        if (string.IsNullOrWhiteSpace(subject)) return (false, "Cần tên chủ thể (CN).", 0);
        var ks = keySize is 2048 or 3072 or 4096 ? keySize : 2048;
        using var rsa = RSA.Create(ks);
        var serial = await GenSerialAsync();
        var cert = new Certificate
        {
            Subject = subject.Trim(),
            Serial = serial,
            ProviderName = string.IsNullOrWhiteSpace(providerName) ? "Internal PKI" : providerName.Trim(),
            TaxCode = taxCode?.Trim(),
            KeySize = ks,
            ThumbprintSha256 = Sha256Hex(serial + "|" + subject.Trim()),
            PublicKeyPem = rsa.ExportSubjectPublicKeyInfoPem(),
            PrivateKeyPem = rsa.ExportPkcs8PrivateKeyPem(),
            Algorithm = "SHA256withRSA",
            NotBefore = DateTime.UtcNow.Date,
            NotAfter = DateTime.UtcNow.Date.AddYears(years <= 0 ? 3 : years),
            SealImageUrl = string.IsNullOrWhiteSpace(sealImageUrl) ? null : sealImageUrl.Trim()
        };
        db.Certificates.Add(cert);
        await db.SaveChangesAsync();
        return (true, $"Đã tạo chứng thư số (RSA {ks}).", cert.Id);
    }

    public async Task<(bool ok, string msg)> UpdateCertAsync(int id, string subject, string? providerName, string? taxCode, DateTime? notAfter, string? sealImageUrl = null, bool updateSealImage = false)
    {
        var c = await db.Certificates.FirstOrDefaultAsync(x => x.Id == id);
        if (c == null) return (false, "Không tìm thấy chứng thư số.");
        if (string.IsNullOrWhiteSpace(subject)) return (false, "Cần tên chủ thể (CN).");
        c.Subject = subject.Trim();
        if (!string.IsNullOrWhiteSpace(providerName)) c.ProviderName = providerName.Trim();
        c.TaxCode = taxCode?.Trim();
        if (notAfter.HasValue && notAfter.Value > c.NotBefore) c.NotAfter = notAfter.Value;
        if (updateSealImage) c.SealImageUrl = string.IsNullOrWhiteSpace(sealImageUrl) ? null : sealImageUrl.Trim();
        await db.SaveChangesAsync();
        return (true, "Đã cập nhật chứng thư số.");
    }

    public async Task<(bool ok, string msg)> DeleteCertAsync(int id)
    {
        var c = await db.Certificates.FirstOrDefaultAsync(x => x.Id == id);
        if (c == null) return (false, "Không tìm thấy chứng thư số.");
        if (await db.SignLogs.AnyAsync(l => l.CertificateId == id) || await db.EnvelopeSigners.AnyAsync(s => s.CertificateId == id))
            return (false, "Không thể xóa chứng thư đã phát sinh lịch sử ký hoặc đang gắn hồ sơ. Hãy dùng Thu hồi (Revoke).");
        db.Certificates.Remove(c);
        await db.SaveChangesAsync();
        return (true, "Đã xóa chứng thư số.");
    }

    public Task<(bool ok, string msg)> RevokeAsync(int id) => RevokeAsync(id, "CESSATION_OF_OPERATION", "Thu hồi theo yêu cầu quản trị");

    public async Task<(bool ok, string msg)> RevokeAsync(int id, string? reasonCode, string? note)
    {
        var c = await db.Certificates.FirstOrDefaultAsync(x => x.Id == id);
        if (c == null) return (false, "Không tìm thấy.");
        if (c.Status == CertStatus.Revoked) return (false, "Chứng thư đã được thu hồi trước đó.");
        c.Status = CertStatus.Revoked;
        c.RevokedAt = DateTime.UtcNow;
        c.RevocationReasonCode = string.IsNullOrWhiteSpace(reasonCode) ? "CESSATION_OF_OPERATION" : reasonCode.Trim().ToUpperInvariant();
        c.RevocationNote = string.IsNullOrWhiteSpace(note) ? "Thu hồi bởi quản trị viên" : note.Trim();
        await db.SaveChangesAsync();
        return (true, $"Đã thu hồi chứng thư ({c.RevocationReasonCode}).");
    }

    public async Task<(bool ok, string msg)> RenewCertAsync(int id, int years)
    {
        var c = await db.Certificates.FirstOrDefaultAsync(x => x.Id == id);
        if (c == null) return (false, "Không tìm thấy chứng thư số.");
        if (c.Status == CertStatus.Revoked) return (false, "Chứng thư đã bị thu hồi vĩnh viễn, không thể gia hạn.");
        var addYears = years <= 0 ? 1 : Math.Min(years, 10);
        var baseDate = c.NotAfter > DateTime.UtcNow.Date ? c.NotAfter : DateTime.UtcNow.Date;
        c.NotAfter = baseDate.AddYears(addYears);
        if (c.Status == CertStatus.Expired || c.Status == CertStatus.Suspended) c.Status = CertStatus.Active;
        await db.SaveChangesAsync();
        return (true, $"Đã gia hạn chứng thư đến {c.NotAfter:dd/MM/yyyy}.");
    }

    public async Task<object> CertMonitorAsync()
    {
        var certs = await db.Certificates.AsNoTracking().OrderBy(c => c.NotAfter).ToListAsync();
        var today = DateTime.UtcNow.Date;
        var revoked = certs.Where(c => c.Status == CertStatus.Revoked).ToList();
        var expired = certs.Where(c => c.Status != CertStatus.Revoked && (c.Status == CertStatus.Expired || c.NotAfter.Date < today)).ToList();
        var active = certs.Where(c => c.Status == CertStatus.Active && c.NotAfter.Date >= today).ToList();
        var exp7 = active.Where(c => c.DaysUntilExpiry <= 7).ToList();
        var exp30 = active.Where(c => c.DaysUntilExpiry is > 7 and <= 30).ToList();
        var exp90 = active.Where(c => c.DaysUntilExpiry is > 30 and <= 90).ToList();
        var healthy = active.Where(c => c.DaysUntilExpiry > 90).ToList();

        return new
        {
            total = certs.Count,
            activeCount = active.Count,
            expiring7Count = exp7.Count,
            expiring30Count = exp30.Count,
            expiring90Count = exp90.Count,
            expiredCount = expired.Count,
            revokedCount = revoked.Count,
            healthyCount = healthy.Count,
            expiringItems = active.Where(c => c.DaysUntilExpiry <= 90).Select(c => new
            {
                c.Id, c.Subject, c.Serial, c.ProviderName, c.NotAfter, c.DaysUntilExpiry,
                bucket = c.DaysUntilExpiry <= 7 ? "<= 7 ngày" : c.DaysUntilExpiry <= 30 ? "<= 30 ngày" : "<= 90 ngày"
            }),
            revokedItems = revoked.Select(c => new
            {
                c.Id, c.Subject, c.Serial, c.ProviderName, c.RevokedAt, c.RevocationReasonCode, c.RevocationNote
            })
        };
    }

    public async Task<SignResult> SignAsync(int certId, string docName, string content)
        => await SignInternalAsync(certId, docName, content, null, null, null, "Sign", "RSA-2048");

    private async Task<SignResult> SignInternalAsync(int certId, string docName, string content, int? envelopeId, string? envelopeCode, string? signerName, string actionType, string authMethod)
    {
        var c = await db.Certificates.AsNoTracking().FirstOrDefaultAsync(x => x.Id == certId);
        if (c == null) return new(false, "Không tìm thấy chứng thư.", null, null, null, null);
        if (!c.IsUsable) return new(false, "Chứng thư không hợp lệ (đã thu hồi/hết hạn).", null, null, null, null);
        if (string.IsNullOrEmpty(content)) return new(false, "Nội dung rỗng.", null, null, null, null);

        var bytes = Encoding.UTF8.GetBytes(content);
        using var rsa = RSA.Create();
        rsa.ImportFromPem(c.PrivateKeyPem);
        var sig = rsa.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var sigB64 = Convert.ToBase64String(sig);
        var hashHex = Sha256Hex(content);

        db.SignLogs.Add(new SignLog
        {
            CertificateId = c.Id,
            EnvelopeId = envelopeId,
            EnvelopeCode = envelopeCode,
            SignerName = signerName ?? c.Subject,
            DocName = string.IsNullOrWhiteSpace(docName) ? "document" : docName.Trim(),
            Hash = hashHex,
            Signature = sigB64,
            ContentLength = bytes.Length,
            ActionType = actionType,
            AuthMethod = authMethod
        });
        await db.SaveChangesAsync();
        return new(true, "Đã ký thành công.", hashHex, sigB64, c.Serial, c.Algorithm);
    }

    public async Task<VerifyResult> VerifyAsync(string serial, string content, string signatureB64)
    {
        var c = await GetBySerialAsync((serial ?? "").Trim());
        if (c == null) return new(false, "Không tìm thấy chứng thư theo serial.", null, null, null, null, "NOT_FOUND");
        byte[] sig;
        try { sig = Convert.FromBase64String((signatureB64 ?? "").Trim()); }
        catch { return new(false, "Chữ ký không đúng định dạng base64.", c.Subject, c.Serial, null, Ui.Cert(c).text, "INVALID_FORMAT"); }

        using var rsa = RSA.Create();
        rsa.ImportFromPem(c.PublicKeyPem);
        var cryptoOk = rsa.VerifyData(Encoding.UTF8.GetBytes(content ?? ""), sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        DateTime? signedAt = cryptoOk ? (await db.SignLogs.IgnoreQueryFilters()
            .Where(l => l.CertificateId == c.Id && l.Signature == signatureB64!.Trim())
            .OrderByDescending(l => l.Id).Select(l => (DateTime?)l.CreatedAt).FirstOrDefaultAsync()) : null;

        var certStatusText = Ui.Cert(c).text;
        if (!cryptoOk)
            return new(false, "Chữ ký KHÔNG hợp lệ — nội dung đã bị thay đổi hoặc sai chữ ký.", c.Subject, c.Serial, signedAt, certStatusText, "TAMPERED");

        if (c.Status == CertStatus.Revoked)
        {
            var reason = string.IsNullOrWhiteSpace(c.RevocationReasonCode) ? "REVOKED" : c.RevocationReasonCode;
            return new(false, $"Chữ ký bị TỪ CHỐI: Chứng thư số đã bị THU HỒI ({reason}).", c.Subject, c.Serial, signedAt, certStatusText, "REVOKED");
        }
        if (c.Status == CertStatus.Suspended)
            return new(false, "Chữ ký tạm không hiệu lực: Chứng thư số đang bị TẠM ĐÌNH CHỈ.", c.Subject, c.Serial, signedAt, certStatusText, "SUSPENDED");
        if (c.Status == CertStatus.Expired || DateTime.UtcNow.Date > c.NotAfter.Date)
            return new(false, $"Chữ ký bị TỪ CHỐI: Chứng thư số đã HẾT HẠN ngày {c.NotAfter:dd/MM/yyyy}.", c.Subject, c.Serial, signedAt, certStatusText, "EXPIRED");

        return new(true, "Chữ ký HỢP LỆ — nội dung toàn vẹn & chứng thư số còn hiệu lực.", c.Subject, c.Serial, signedAt, certStatusText, "VALID");
    }

    public async Task<object> VerifyPublicAsync(string? query, string? documentHash, string? envelopeCode, string? serial, string? content, string? signatureB64)
    {
        await ExpireOverdueEnvelopesAsync();

        // Case 1: Full RSA Signature verification (serial + content + signature)
        if (!string.IsNullOrWhiteSpace(serial) && !string.IsNullOrWhiteSpace(signatureB64) && content != null)
        {
            var vr = await VerifyAsync(serial, content, signatureB64);
            var cert = await GetBySerialAsync(serial.Trim());
            await RecordVerifyAuditAsync(serial.Trim(), "RsaSignature", vr.verdictCode ?? (vr.valid ? "VALID" : "TAMPERED"), cert?.Serial, null, vr.msg);
            return new
            {
                valid = vr.valid,
                verdictCode = vr.verdictCode ?? (vr.valid ? "VALID" : "TAMPERED"),
                msg = vr.msg,
                subject = vr.subject,
                serial = vr.serial,
                signedAt = vr.signedAt,
                certStatus = vr.certStatus,
                certificate = cert == null ? null : MapCertPublic(cert),
                matchedEnvelope = (object?)null,
                signerChain = Array.Empty<object>(),
                matchedLogs = Array.Empty<object>(),
                qrPayload = cert != null ? $"MINISIGN|CERT|{cert.Serial}" : "MINISIGN|VERIFY"
            };
        }

        // Normalize lookup keys from query / documentHash / envelopeCode / serial
        var q = (query ?? "").Trim();
        var hashInput = (documentHash ?? "").Trim().ToLowerInvariant();
        var envCodeInput = (envelopeCode ?? "").Trim();
        var serialInput = (serial ?? "").Trim();

        if (!string.IsNullOrEmpty(q))
        {
            if (q.Length == 64 && q.All(ch => Uri.IsHexDigit(ch)) && string.IsNullOrEmpty(hashInput)) hashInput = q.ToLowerInvariant();
            else if (q.StartsWith("HS-", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(envCodeInput)) envCodeInput = q;
            else if (string.IsNullOrEmpty(serialInput)) serialInput = q;
        }

        SignEnvelope? env = null;
        if (!string.IsNullOrEmpty(envCodeInput))
        {
            env = await db.SignEnvelopes.IgnoreQueryFilters().AsNoTracking()
                .Include(e => e.Signers.OrderBy(s => s.StepOrder)).ThenInclude(s => s.Certificate)
                .FirstOrDefaultAsync(e => e.Code.ToLower() == envCodeInput.ToLower());
        }
        if (env == null && !string.IsNullOrEmpty(hashInput))
        {
            env = await db.SignEnvelopes.IgnoreQueryFilters().AsNoTracking()
                .Include(e => e.Signers.OrderBy(s => s.StepOrder)).ThenInclude(s => s.Certificate)
                .OrderByDescending(e => e.Id)
                .FirstOrDefaultAsync(e => e.ContentHash.ToLower() == hashInput);
        }

        var logs = new List<SignLog>();
        if (!string.IsNullOrEmpty(hashInput))
        {
            logs = await db.SignLogs.IgnoreQueryFilters().AsNoTracking().Include(l => l.Certificate)
                .Where(l => l.Hash.ToLower() == hashInput)
                .OrderByDescending(l => l.Id).Take(20).ToListAsync();
        }
        else if (env != null)
        {
            logs = await db.SignLogs.IgnoreQueryFilters().AsNoTracking().Include(l => l.Certificate)
                .Where(l => l.EnvelopeId == env.Id || l.Hash == env.ContentHash)
                .OrderByDescending(l => l.Id).Take(20).ToListAsync();
        }

        Certificate? matchedCert = null;
        if (!string.IsNullOrEmpty(serialInput))
        {
            matchedCert = await GetBySerialAsync(serialInput);
            if (matchedCert != null && logs.Count == 0)
            {
                logs = await db.SignLogs.IgnoreQueryFilters().AsNoTracking().Include(l => l.Certificate)
                    .Where(l => l.CertificateId == matchedCert.Id)
                    .OrderByDescending(l => l.Id).Take(10).ToListAsync();
            }
        }
        else if (env != null)
        {
            matchedCert = env.Signers.FirstOrDefault(s => s.Status == SignerStatus.Signed)?.Certificate
                ?? env.Signers.FirstOrDefault()?.Certificate;
        }
        else if (logs.Count > 0)
        {
            matchedCert = logs[0].Certificate;
        }

        if (env == null && matchedCert == null && logs.Count == 0)
        {
            var rawQ = !string.IsNullOrEmpty(hashInput) ? hashInput : !string.IsNullOrEmpty(envCodeInput) ? envCodeInput : serialInput;
            await RecordVerifyAuditAsync(rawQ, "Hash", "NOT_FOUND", null, null, "Không tìm thấy dữ liệu khớp mã băm / hồ sơ / serial.");
            return new
            {
                valid = false,
                verdictCode = "NOT_FOUND",
                msg = "Không tìm thấy hồ sơ, chứng thư số hoặc nhật ký ký khớp dữ liệu tra cứu.",
                subject = (string?)null,
                serial = (string?)null,
                signedAt = (DateTime?)null,
                certStatus = (string?)null,
                certificate = (object?)null,
                matchedEnvelope = (object?)null,
                signerChain = Array.Empty<object>(),
                matchedLogs = Array.Empty<object>(),
                qrPayload = $"MINISIGN|NOT_FOUND|{rawQ}"
            };
        }

        var certsInChain = new List<Certificate>();
        if (env != null)
        {
            certsInChain.AddRange(env.Signers.Where(s => s.Certificate != null).Select(s => s.Certificate!));
        }
        if (matchedCert != null && certsInChain.All(c => c.Id != matchedCert.Id))
            certsInChain.Add(matchedCert);

        var hasRevoked = certsInChain.Any(c => c.Status == CertStatus.Revoked);
        var hasExpired = certsInChain.Any(c => c.Status == CertStatus.Expired || DateTime.UtcNow.Date > c.NotAfter.Date);
        var hasSuspended = certsInChain.Any(c => c.Status == CertStatus.Suspended);

        // Verify mathematical RSA signatures inside envelope/logs
        var cryptoFailed = false;
        if (env != null)
        {
            foreach (var s in env.Signers.Where(x => x.Status == SignerStatus.Signed && !string.IsNullOrEmpty(x.Signature) && x.Certificate != null))
            {
                try
                {
                    using var rsa = RSA.Create();
                    rsa.ImportFromPem(s.Certificate!.PublicKeyPem);
                    if (!rsa.VerifyData(Encoding.UTF8.GetBytes(env.Content), Convert.FromBase64String(s.Signature!), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                        cryptoFailed = true;
                }
                catch { cryptoFailed = true; }
            }
        }

        string verdictCode;
        bool valid;
        string msg;
        if (cryptoFailed)
        {
            verdictCode = "TAMPERED";
            valid = false;
            msg = "Cảnh báo: Phát hiện sai lệch chữ ký mật mã RSA trên hồ sơ.";
        }
        else if (hasRevoked)
        {
            var rev = certsInChain.First(c => c.Status == CertStatus.Revoked);
            verdictCode = "REVOKED";
            valid = false;
            msg = $"Cảnh báo thu hồi: Chứng thư {rev.Serial} ({rev.Subject}) đã bị THU HỒI ({rev.RevocationReasonCode ?? "REVOKED"}).";
        }
        else if (hasExpired)
        {
            var exp = certsInChain.First(c => c.Status == CertStatus.Expired || DateTime.UtcNow.Date > c.NotAfter.Date);
            verdictCode = "EXPIRED";
            valid = false;
            msg = $"Chứng thư số {exp.Serial} đã HẾT HẠN ngày {exp.NotAfter:dd/MM/yyyy}.";
        }
        else if (hasSuspended)
        {
            verdictCode = "SUSPENDED";
            valid = false;
            msg = "Chứng thư số đang bị tạm đình chỉ.";
        }
        else if (env != null && env.Status == EnvelopeStatus.Rejected)
        {
            verdictCode = "DECLINED";
            valid = false;
            msg = $"Hồ sơ {env.Code} đã bị từ chối ký ({env.DeclineReason ?? "Từ chối"}).";
        }
        else if (env != null && env.Status == EnvelopeStatus.Expired)
        {
            verdictCode = "EXPIRED_SLA";
            valid = false;
            msg = $"Hồ sơ {env.Code} đã quá hạn SLA trình ký.";
        }
        else
        {
            verdictCode = "VALID";
            valid = true;
            msg = env != null
                ? $"Xác thực thành công hồ sơ {env.Code} ({Ui.Stage(env.WorkflowStage).text}) — SHA-256 toàn vẹn & chứng thư hợp lệ."
                : matchedCert != null
                    ? $"Chứng thư số {matchedCert.Serial} ({matchedCert.Subject}) ĐANG HIỆU LỰC & không bị thu hồi."
                    : "Mã băm SHA-256 trùng khớp nhật ký ký số hợp lệ.";
        }

        var methodUsed = !string.IsNullOrEmpty(hashInput) ? "Hash" : env != null ? "EnvelopeCode" : "CertSerial";
        await RecordVerifyAuditAsync(
            !string.IsNullOrEmpty(hashInput) ? hashInput : env?.Code ?? matchedCert?.Serial ?? q,
            methodUsed, verdictCode, matchedCert?.Serial, env?.Code, msg);

        return new
        {
            valid,
            verdictCode,
            msg,
            subject = matchedCert?.Subject,
            serial = matchedCert?.Serial,
            signedAt = logs.FirstOrDefault()?.CreatedAt ?? env?.CompletedAt ?? env?.Signers.Where(s => s.SignedAt.HasValue).Max(s => s.SignedAt),
            certStatus = matchedCert != null ? Ui.Cert(matchedCert).text : null,
            certificate = matchedCert == null ? null : MapCertPublic(matchedCert),
            matchedEnvelope = env == null ? null : new
            {
                env.Id, env.Code, env.DocName, env.Category, env.ContentHash,
                status = (int)env.Status, statusText = Ui.Envelope(env.Status).text, statusCss = Ui.Envelope(env.Status).css,
                workflowStage = (int)env.WorkflowStage, workflowStageText = Ui.Stage(env.WorkflowStage).text,
                env.CreatedAt, env.SentAt, env.CompletedAt, env.ExpiresAt
            },
            signerChain = env == null ? Array.Empty<object>() : env.Signers.OrderBy(s => s.StepOrder).Select(s => new
            {
                s.Id, s.StepOrder, s.SignerName, s.SignerEmail, s.RoleName, s.AuthMethod,
                status = (int)s.Status, statusText = Ui.Signer(s.Status).text, statusCss = Ui.Signer(s.Status).css,
                s.SignedAt,
                signaturePreview = string.IsNullOrEmpty(s.Signature) ? null : (s.Signature.Length > 36 ? s.Signature[..36] + "…" : s.Signature),
                certSubject = s.Certificate?.Subject,
                certSerial = s.Certificate?.Serial,
                certProvider = s.Certificate?.ProviderName,
                certStatus = s.Certificate != null ? Ui.Cert(s.Certificate).text : "—",
                certStatusCss = s.Certificate != null ? Ui.Cert(s.Certificate).css : "secondary",
                certRevokedAt = s.Certificate?.RevokedAt,
                certNotBefore = s.Certificate?.NotBefore,
                certNotAfter = s.Certificate?.NotAfter
            }).Cast<object>().ToArray(),
            matchedLogs = logs.Select(l => new
            {
                l.Id, l.DocName, l.Hash, l.EnvelopeCode, l.SignerName, l.ActionType, l.AuthMethod, l.CreatedAt,
                certSubject = l.Certificate?.Subject,
                certSerial = l.Certificate?.Serial
            }).Cast<object>().ToArray(),
            qrPayload = env != null ? $"MINISIGN|ENV|{env.Code}|{env.ContentHash}" : $"MINISIGN|CERT|{matchedCert?.Serial}"
        };
    }

    private async Task RecordVerifyAuditAsync(string query, string method, string resultCode, string? certSerial, string? envCode, string summary)
    {
        try
        {
            db.VerifyAuditLogs.Add(new VerifyAuditLog
            {
                QueryInput = query.Length > 128 ? query[..128] : query,
                Method = method,
                ResultCode = resultCode,
                CertSerial = certSerial,
                EnvelopeCode = envCode,
                Summary = summary
            });
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            /* non-blocking audit log */
            Console.Error.WriteLine($"[MiniSign] Verify audit log write skipped ({ex.GetType().Name})");
        }
    }

    private static object MapCertPublic(Certificate c) => new
    {
        c.Id, c.Subject, c.Serial, c.ProviderName, c.TaxCode, c.KeySize, c.Algorithm, c.ThumbprintSha256,
        c.NotBefore, c.NotAfter, c.DaysUntilExpiry,
        status = (int)c.Status, statusText = Ui.Cert(c).text, statusCss = Ui.Cert(c).css,
        usable = c.IsUsable, c.RevokedAt, c.RevocationReasonCode, c.RevocationNote,
        sealImageUrl = c.SealImageUrl,
        sealPreviewUrl = !string.IsNullOrWhiteSpace(c.SealImageUrl) ? c.SealImageUrl : $"/api/v1/certs/{c.Id}/seal.svg",
        hasCustomSeal = !string.IsNullOrWhiteSpace(c.SealImageUrl)
    };

    public async Task<List<SignEnvelope>> EnvelopesAsync()
    {
        await ExpireOverdueEnvelopesAsync();
        return await db.SignEnvelopes
            .AsNoTracking()
            .Include(e => e.Signers.OrderBy(s => s.StepOrder)).ThenInclude(s => s.Certificate)
            .OrderByDescending(e => e.Id).ToListAsync();
    }

    public async Task<SignEnvelope?> GetEnvelopeAsync(int id)
    {
        var env = await db.SignEnvelopes
            .Include(e => e.Signers.OrderBy(s => s.StepOrder)).ThenInclude(s => s.Certificate)
            .FirstOrDefaultAsync(e => e.Id == id);
        if (env != null && env.Status == EnvelopeStatus.Pending && env.ExpiresAt.HasValue && env.ExpiresAt.Value < DateTime.UtcNow)
        {
            env.Status = EnvelopeStatus.Expired;
            env.WorkflowStage = WorkflowStage.Expired;
            foreach (var s in env.Signers.Where(x => x.Status is SignerStatus.Waiting or SignerStatus.Pending))
                s.Status = SignerStatus.Skipped;
            await db.SaveChangesAsync();
        }
        return env;
    }

    public async Task<int> ExpireOverdueEnvelopesAsync()
    {
        var now = DateTime.UtcNow;
        var overdueIds = await db.SignEnvelopes
            .AsNoTracking()
            .Where(e => e.Status == EnvelopeStatus.Pending && e.ExpiresAt != null && e.ExpiresAt < now)
            .Select(e => e.Id)
            .ToListAsync();
        if (overdueIds.Count == 0) return 0;

        await db.EnvelopeSigners
            .Where(s => overdueIds.Contains(s.EnvelopeId) && (s.Status == SignerStatus.Waiting || s.Status == SignerStatus.Pending))
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, SignerStatus.Skipped));

        await db.SignEnvelopes
            .Where(e => overdueIds.Contains(e.Id))
            .ExecuteUpdateAsync(u => u
                .SetProperty(e => e.Status, EnvelopeStatus.Expired)
                .SetProperty(e => e.WorkflowStage, WorkflowStage.Expired));

        return overdueIds.Count;
    }

    public Task<(bool ok, string msg, int id)> CreateEnvelopeAsync(string docName, string content, List<CreateSignerInput> signers)
        => CreateEnvelopeAsync(docName, content, signers, isDraft: false, category: "Hợp đồng", routingMode: "Sequential", slaHours: 72);

    public async Task<(bool ok, string msg, int id)> CreateEnvelopeAsync(
        string docName, string content, List<CreateSignerInput> signers,
        bool isDraft, string? category, string? routingMode, int slaHours)
    {
        if (string.IsNullOrWhiteSpace(docName)) return (false, "Cần tên tài liệu.", 0);
        if (string.IsNullOrWhiteSpace(content)) return (false, "Cần nội dung tài liệu.", 0);
        if (signers == null || signers.Count == 0) return (false, "Cần ít nhất 1 người ký.", 0);

        foreach (var s in signers)
        {
            if (string.IsNullOrWhiteSpace(s.SignerName)) return (false, "Thiếu tên người ký.", 0);
            var cert = await db.Certificates.AsNoTracking().FirstOrDefaultAsync(c => c.Id == s.CertificateId);
            if (cert == null || !cert.IsUsable) return (false, $"Chứng thư của {s.SignerName} không hợp lệ.", 0);
        }

        var now = DateTime.UtcNow;
        var hours = slaHours > 0 ? slaHours : 72;
        var code = $"HS-{now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
        var env = new SignEnvelope
        {
            Code = code,
            DocName = docName.Trim(),
            Category = string.IsNullOrWhiteSpace(category) ? "Hợp đồng" : category.Trim(),
            RoutingMode = string.IsNullOrWhiteSpace(routingMode) ? "Sequential" : routingMode.Trim(),
            Content = content,
            ContentHash = Sha256Hex(content),
            Status = isDraft ? EnvelopeStatus.Draft : EnvelopeStatus.Pending,
            WorkflowStage = isDraft ? WorkflowStage.Draft : WorkflowStage.Sent,
            SlaHours = hours,
            SentAt = isDraft ? null : now,
            ExpiresAt = isDraft ? null : now.AddHours(hours)
        };
        db.SignEnvelopes.Add(env);
        await db.SaveChangesAsync();

        var isParallel = string.Equals(env.RoutingMode, "Parallel", StringComparison.OrdinalIgnoreCase);
        for (int i = 0; i < signers.Count; i++)
        {
            var s = signers[i];
            var activeAtCreate = !isDraft && (i == 0 || isParallel);
            db.EnvelopeSigners.Add(new EnvelopeSigner
            {
                EnvelopeId = env.Id,
                StepOrder = i + 1,
                SignerName = s.SignerName.Trim(),
                SignerEmail = (s.SignerEmail ?? "").Trim(),
                RoleName = string.IsNullOrWhiteSpace(s.RoleName) ? $"Người ký #{i + 1}" : s.RoleName.Trim(),
                AuthMethod = string.IsNullOrWhiteSpace(s.AuthMethod) ? "EmailOTP" : s.AuthMethod.Trim(),
                CertificateId = s.CertificateId,
                OtpCode = RandomNumberGenerator.GetInt32(100000, 999999).ToString(),
                OtpExpiresAt = now.AddMinutes(15),
                ActivatedAt = activeAtCreate ? now : null,
                Status = activeAtCreate ? SignerStatus.Pending : SignerStatus.Waiting
            });
        }
        await db.SaveChangesAsync();
        return (true, isDraft ? "Đã lưu bản nháp hồ sơ trình ký." : "Đã phát hành hồ sơ trình ký.", env.Id);
    }

    public async Task<(bool ok, string msg)> UpdateEnvelopeAsync(
        int id, string docName, string content, string? category, string? routingMode, int? slaHours, List<CreateSignerInput>? signers)
    {
        var env = await db.SignEnvelopes.Include(e => e.Signers).FirstOrDefaultAsync(e => e.Id == id);
        if (env == null) return (false, "Không tìm thấy hồ sơ.");
        if (env.Status is EnvelopeStatus.Completed or EnvelopeStatus.Rejected or EnvelopeStatus.Expired)
            return (false, "Không thể chỉnh sửa hồ sơ đã kết thúc.");
        if (env.Signers.Any(s => s.Status == SignerStatus.Signed))
            return (false, "Không thể chỉnh sửa hồ sơ đã có người ký thực hiện.");
        if (string.IsNullOrWhiteSpace(docName) || string.IsNullOrWhiteSpace(content))
            return (false, "Cần tên tài liệu và nội dung.");

        env.DocName = docName.Trim();
        env.Content = content;
        env.ContentHash = Sha256Hex(content);
        if (!string.IsNullOrWhiteSpace(category)) env.Category = category.Trim();
        if (!string.IsNullOrWhiteSpace(routingMode)) env.RoutingMode = routingMode.Trim();
        if (slaHours.HasValue && slaHours.Value > 0) env.SlaHours = slaHours.Value;

        if (signers != null && signers.Count > 0)
        {
            foreach (var s in signers)
            {
                if (string.IsNullOrWhiteSpace(s.SignerName)) return (false, "Thiếu tên người ký.");
                var cert = await db.Certificates.AsNoTracking().FirstOrDefaultAsync(c => c.Id == s.CertificateId);
                if (cert == null || !cert.IsUsable) return (false, $"Chứng thư của {s.SignerName} không hợp lệ.");
            }
            db.EnvelopeSigners.RemoveRange(env.Signers);
            var now = DateTime.UtcNow;
            var isDraft = env.Status == EnvelopeStatus.Draft;
            var isParallel = string.Equals(env.RoutingMode, "Parallel", StringComparison.OrdinalIgnoreCase);
            for (int i = 0; i < signers.Count; i++)
            {
                var s = signers[i];
                var active = !isDraft && (i == 0 || isParallel);
                db.EnvelopeSigners.Add(new EnvelopeSigner
                {
                    EnvelopeId = env.Id,
                    StepOrder = i + 1,
                    SignerName = s.SignerName.Trim(),
                    SignerEmail = (s.SignerEmail ?? "").Trim(),
                    RoleName = string.IsNullOrWhiteSpace(s.RoleName) ? $"Người ký #{i + 1}" : s.RoleName.Trim(),
                    AuthMethod = string.IsNullOrWhiteSpace(s.AuthMethod) ? "EmailOTP" : s.AuthMethod.Trim(),
                    CertificateId = s.CertificateId,
                    OtpCode = RandomNumberGenerator.GetInt32(100000, 999999).ToString(),
                    OtpExpiresAt = now.AddMinutes(15),
                    ActivatedAt = active ? now : null,
                    Status = active ? SignerStatus.Pending : SignerStatus.Waiting
                });
            }
        }

        await db.SaveChangesAsync();
        return (true, "Đã cập nhật hồ sơ trình ký.");
    }

    public async Task<(bool ok, string msg)> PublishEnvelopeAsync(int id)
    {
        var env = await db.SignEnvelopes.Include(e => e.Signers.OrderBy(s => s.StepOrder)).FirstOrDefaultAsync(e => e.Id == id);
        if (env == null) return (false, "Không tìm thấy hồ sơ.");
        if (env.Status != EnvelopeStatus.Draft) return (false, "Chỉ có thể phát hành hồ sơ đang ở trạng thái Nháp (Draft).");
        if (env.Signers.Count == 0) return (false, "Hồ sơ chưa có người ký.");

        var now = DateTime.UtcNow;
        env.Status = EnvelopeStatus.Pending;
        env.WorkflowStage = WorkflowStage.Sent;
        env.SentAt = now;
        env.ExpiresAt = now.AddHours(env.SlaHours > 0 ? env.SlaHours : 72);

        var isParallel = string.Equals(env.RoutingMode, "Parallel", StringComparison.OrdinalIgnoreCase);
        var ordered = env.Signers.OrderBy(s => s.StepOrder).ToList();
        for (int i = 0; i < ordered.Count; i++)
        {
            var s = ordered[i];
            if (i == 0 || isParallel)
            {
                s.Status = SignerStatus.Pending;
                s.ActivatedAt = now;
                if (string.IsNullOrEmpty(s.OtpCode)) s.OtpCode = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
                s.OtpExpiresAt = now.AddMinutes(15);
            }
        }

        await db.SaveChangesAsync();
        return (true, $"Đã phát hành hồ sơ {env.Code} tới {ordered[0].SignerName}.");
    }

    public async Task<(bool ok, string msg)> DeleteEnvelopeAsync(int id)
    {
        var env = await db.SignEnvelopes.Include(e => e.Signers).FirstOrDefaultAsync(e => e.Id == id);
        if (env == null) return (false, "Không tìm thấy hồ sơ.");
        if (env.Status == EnvelopeStatus.Completed)
            return (false, "Không thể xóa hồ sơ đã hoàn tất ký số (lưu vết kiểm toán bắt buộc).");
        db.EnvelopeSigners.RemoveRange(env.Signers);
        db.SignEnvelopes.Remove(env);
        await db.SaveChangesAsync();
        return (true, $"Đã xóa hồ sơ {env.Code}.");
    }

    public async Task<(bool ok, string msg)> RemindEnvelopeAsync(int id)
    {
        var env = await db.SignEnvelopes.Include(e => e.Signers).FirstOrDefaultAsync(e => e.Id == id);
        if (env == null) return (false, "Không tìm thấy hồ sơ.");
        if (env.Status != EnvelopeStatus.Pending) return (false, "Hồ sơ không ở trạng thái chờ ký.");
        var active = env.Signers.Where(s => s.Status == SignerStatus.Pending).OrderBy(s => s.StepOrder).ToList();
        if (active.Count == 0) return (false, "Không có người ký đang chờ.");

        var now = DateTime.UtcNow;
        foreach (var s in active)
        {
            s.ReminderCount++;
            s.LastRemindedAt = now;
            if (string.IsNullOrEmpty(s.OtpCode)) s.OtpCode = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
            s.OtpExpiresAt = now.AddMinutes(15);
        }
        await db.SaveChangesAsync();
        var names = string.Join(", ", active.Select(s => s.SignerName));
        return (true, $"Đã gửi nhắc ký & gia hạn OTP cho: {names}.");
    }

    public async Task<(bool ok, string msg, string? otp, DateTime? expiresAt, string? maskedEmail)> SendSignerOtpAsync(int envelopeId, int signerId)
    {
        var env = await db.SignEnvelopes.Include(e => e.Signers).FirstOrDefaultAsync(e => e.Id == envelopeId);
        if (env == null) return (false, "Không tìm thấy hồ sơ.", null, null, null);
        if (env.ExpiresAt.HasValue && env.ExpiresAt.Value < DateTime.UtcNow && env.Status == EnvelopeStatus.Pending)
        {
            env.Status = EnvelopeStatus.Expired;
            env.WorkflowStage = WorkflowStage.Expired;
            await db.SaveChangesAsync();
            return (false, "Hồ sơ đã quá hạn SLA ký.", null, null, null);
        }
        if (env.Status != EnvelopeStatus.Pending) return (false, "Hồ sơ không ở trạng thái chờ ký.", null, null, null);
        var signer = env.Signers.FirstOrDefault(s => s.Id == signerId);
        if (signer == null) return (false, "Không tìm thấy người ký.", null, null, null);
        if (signer.Status != SignerStatus.Pending) return (false, "Chưa đến lượt ký hoặc đã xử lý.", null, null, null);

        var otp = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
        signer.OtpCode = otp;
        signer.OtpExpiresAt = DateTime.UtcNow.AddMinutes(15);
        await db.SaveChangesAsync();

        var masked = MaskEmail(signer.SignerEmail);
        return (true, $"Đã cấp mã OTP xác thực mới (hiệu lực 15 phút) cho {signer.SignerName}.", otp, signer.OtpExpiresAt, masked);
    }

    private static string MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@')) return email ?? "";
        var parts = email.Split('@', 2);
        var local = parts[0];
        var prefix = local.Length == 0 ? "***" : local[..1] + "***";
        return $"{prefix}@{parts[1]}";
    }

    public async Task<(bool ok, string msg)> SignEnvelopeStepAsync(int envelopeId, int signerId, string otp)
    {
        var env = await db.SignEnvelopes.Include(e => e.Signers.OrderBy(s => s.StepOrder)).FirstOrDefaultAsync(e => e.Id == envelopeId);
        if (env == null) return (false, "Không tìm thấy hồ sơ.");
        if (env.Status == EnvelopeStatus.Pending && env.ExpiresAt.HasValue && env.ExpiresAt.Value < DateTime.UtcNow)
        {
            env.Status = EnvelopeStatus.Expired;
            env.WorkflowStage = WorkflowStage.Expired;
            await db.SaveChangesAsync();
            return (false, "Hồ sơ đã hết hạn SLA (Expired), không thể ký.");
        }
        if (env.Status != EnvelopeStatus.Pending) return (false, "Hồ sơ không ở trạng thái chờ ký.");
        var signer = env.Signers.FirstOrDefault(s => s.Id == signerId);
        if (signer == null) return (false, "Không tìm thấy người ký.");
        if (signer.Status != SignerStatus.Pending) return (false, "Chưa đến lượt ký hoặc đã xử lý.");
        if (string.IsNullOrEmpty(signer.OtpCode))
            return (false, "Chưa có mã OTP hiệu lực. Vui lòng gửi mã OTP mới.");
        if (signer.OtpExpiresAt.HasValue && signer.OtpExpiresAt.Value < DateTime.UtcNow)
            return (false, "Mã OTP đã hết hạn. Vui lòng gửi lại mã mới.");
        if (!string.Equals(signer.OtpCode, (otp ?? "").Trim(), StringComparison.Ordinal))
            return (false, "Mã OTP xác thực không đúng.");

        return await CompleteSignerStepAsync(env, signer, signer.CertificateId, "EnvelopeStep", signer.AuthMethod);
    }

    public async Task<(bool ok, string msg)> SignEnvelopeStepWithCertAsync(int envelopeId, int signerId, int? certificateId, string? confirmPin)
    {
        var env = await db.SignEnvelopes.Include(e => e.Signers.OrderBy(s => s.StepOrder)).FirstOrDefaultAsync(e => e.Id == envelopeId);
        if (env == null) return (false, "Không tìm thấy hồ sơ.");
        if (env.Status == EnvelopeStatus.Pending && env.ExpiresAt.HasValue && env.ExpiresAt.Value < DateTime.UtcNow)
        {
            env.Status = EnvelopeStatus.Expired;
            env.WorkflowStage = WorkflowStage.Expired;
            await db.SaveChangesAsync();
            return (false, "Hồ sơ đã hết hạn SLA (Expired).");
        }
        if (env.Status != EnvelopeStatus.Pending) return (false, "Hồ sơ không ở trạng thái chờ ký.");
        var signer = env.Signers.FirstOrDefault(s => s.Id == signerId);
        if (signer == null) return (false, "Không tìm thấy người ký.");
        if (signer.Status != SignerStatus.Pending) return (false, "Chưa đến lượt ký hoặc đã xử lý.");
        if (string.IsNullOrWhiteSpace(confirmPin) || confirmPin.Trim().Length < 4)
            return (false, "Cần mã PIN / Xác nhận chứng thư tối thiểu 4 ký tự.");

        var certId = certificateId is > 0 ? certificateId.Value : signer.CertificateId;
        return await CompleteSignerStepAsync(env, signer, certId, "EnvelopeStep", "HSM-PIN");
    }

    private async Task<(bool ok, string msg)> CompleteSignerStepAsync(
        SignEnvelope env, EnvelopeSigner signer, int certId, string actionType, string authMethod)
    {
        var signRes = await SignInternalAsync(certId, env.DocName, env.Content, env.Id, env.Code, signer.SignerName, actionType, authMethod);
        if (!signRes.ok) return (false, signRes.msg);

        var now = DateTime.UtcNow;
        signer.CertificateId = certId;
        signer.Status = SignerStatus.Signed;
        signer.Signature = signRes.signature;
        signer.SignedAt = now;
        signer.OtpCode = "";
        signer.OtpExpiresAt = null;

        var next = env.Signers.Where(s => s.StepOrder > signer.StepOrder && s.Status == SignerStatus.Waiting)
            .OrderBy(s => s.StepOrder).FirstOrDefault();
        var anyPending = env.Signers.Any(s => s.Id != signer.Id && s.Status == SignerStatus.Pending);

        if (next != null)
        {
            next.Status = SignerStatus.Pending;
            next.ActivatedAt ??= now;
            if (string.IsNullOrEmpty(next.OtpCode))
                next.OtpCode = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
            next.OtpExpiresAt = now.AddMinutes(15);
            env.WorkflowStage = signer.StepOrder == 1 ? WorkflowStage.Signer1Signed : WorkflowStage.Signer2Signed;
        }
        else if (anyPending)
        {
            env.WorkflowStage = signer.StepOrder == 1 ? WorkflowStage.Signer1Signed : WorkflowStage.Signer2Signed;
        }
        else
        {
            env.Status = EnvelopeStatus.Completed;
            env.WorkflowStage = WorkflowStage.Completed;
            env.CompletedAt = now;
        }

        await db.SaveChangesAsync();
        return (true, next != null
            ? $"Đã ký bước {signer.StepOrder}, chuyển sang {next.SignerName}."
            : anyPending
                ? $"Đã ký bước {signer.StepOrder}, đang chờ thành viên song song còn lại."
                : "Đã hoàn tất toàn bộ chữ ký trên hồ sơ.");
    }

    public async Task<(bool ok, string msg)> RejectEnvelopeStepAsync(int envelopeId, int signerId, string? reason)
    {
        var env = await db.SignEnvelopes.Include(e => e.Signers).FirstOrDefaultAsync(e => e.Id == envelopeId);
        if (env == null) return (false, "Không tìm thấy hồ sơ.");
        if (env.Status != EnvelopeStatus.Pending) return (false, "Hồ sơ không ở trạng thái chờ ký.");
        var signer = env.Signers.FirstOrDefault(s => s.Id == signerId);
        if (signer == null || signer.Status != SignerStatus.Pending) return (false, "Người ký không hợp lệ.");

        var now = DateTime.UtcNow;
        var cleanReason = string.IsNullOrWhiteSpace(reason) ? "Từ chối ký" : reason.Trim();
        signer.Status = SignerStatus.Rejected;
        signer.RejectReason = cleanReason;
        signer.OtpCode = "";
        signer.OtpExpiresAt = null;
        foreach (var other in env.Signers.Where(s => s.Id != signer.Id && s.Status is SignerStatus.Waiting or SignerStatus.Pending))
            other.Status = SignerStatus.Skipped;

        env.Status = EnvelopeStatus.Rejected;
        env.WorkflowStage = WorkflowStage.Declined;
        env.DeclinedAt = now;
        env.DeclineReason = cleanReason;
        await db.SaveChangesAsync();
        return (true, "Đã từ chối hồ sơ trình ký.");
    }

    public async Task<BulkSignResult> BulkSignAsync(List<int> envelopeIds, int certificateId, string? confirmPin)
    {
        if (envelopeIds == null || envelopeIds.Count == 0)
            return new BulkSignResult(false, "Vui lòng chọn ít nhất 1 hồ sơ để ký hàng loạt.", 0, 0, new());
        if (string.IsNullOrWhiteSpace(confirmPin) || confirmPin.Trim().Length < 4)
            return new BulkSignResult(false, "Cần mã PIN xác nhận (tối thiểu 4 ký tự) để ký hàng loạt.", 0, envelopeIds.Count, new());

        Certificate? chosenCert = null;
        if (certificateId > 0)
        {
            chosenCert = await db.Certificates.AsNoTracking().FirstOrDefaultAsync(c => c.Id == certificateId);
            if (chosenCert == null)
                return new BulkSignResult(false, "Không tìm thấy chứng thư số được chọn.", 0, envelopeIds.Count, new());
            if (!chosenCert.IsUsable)
                return new BulkSignResult(false, $"Chứng thư số '{chosenCert.Subject}' không khả dụng (đã thu hồi hoặc hết hạn).", 0, envelopeIds.Count, new());
        }

        await ExpireOverdueEnvelopesAsync();
        var results = new List<BulkSignItemResult>();
        int signed = 0, failed = 0;

        foreach (var eid in envelopeIds.Distinct())
        {
            var env = await db.SignEnvelopes.Include(e => e.Signers.OrderBy(s => s.StepOrder)).FirstOrDefaultAsync(e => e.Id == eid);
            if (env == null)
            {
                failed++;
                results.Add(new BulkSignItemResult(eid, $"#{eid}", false, "Không tìm thấy hồ sơ."));
                continue;
            }
            if (env.Status != EnvelopeStatus.Pending)
            {
                failed++;
                results.Add(new BulkSignItemResult(eid, env.Code, false, $"Trạng thái '{Ui.Envelope(env.Status).text}' không thể ký."));
                continue;
            }
            var activeSigner = env.Signers.OrderBy(s => s.StepOrder).FirstOrDefault(s => s.Status == SignerStatus.Pending);
            if (activeSigner == null)
            {
                failed++;
                results.Add(new BulkSignItemResult(eid, env.Code, false, "Không có bước ký nào đang chờ."));
                continue;
            }

            var useCertId = chosenCert?.Id ?? activeSigner.CertificateId;
            var (ok, msg) = await CompleteSignerStepAsync(env, activeSigner, useCertId, "BulkSign", "Bulk-PIN");
            if (ok) signed++; else failed++;
            results.Add(new BulkSignItemResult(eid, env.Code, ok, msg));
        }

        return new BulkSignResult(signed > 0, $"Ký hàng loạt hoàn tất: {signed} thành công, {failed} thất bại.", signed, failed, results);
    }

    public Task<List<SignLog>> SignLogsAsync(int? certId)
    {
        var q = db.SignLogs.AsNoTracking().Include(l => l.Certificate).AsQueryable();
        if (certId.HasValue) q = q.Where(l => l.CertificateId == certId.Value);
        return q.OrderByDescending(l => l.Id).Take(300).ToListAsync();
    }

    // ── Signer Contacts Master CRUD ─────────────────────────────────────────
    public Task<List<SignerContact>> ContactsAsync() =>
        db.SignerContacts.AsNoTracking().OrderBy(c => c.ContactCode).ThenBy(c => c.FullName).ToListAsync();

    public async Task<(bool ok, string msg, int id)> CreateContactAsync(SignerContact contact)
    {
        if (string.IsNullOrWhiteSpace(contact.FullName) || string.IsNullOrWhiteSpace(contact.Email))
            return (false, "Cần họ tên và email người ký.", 0);
        var code = string.IsNullOrWhiteSpace(contact.ContactCode)
            ? $"CT-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}"
            : contact.ContactCode.Trim().ToUpperInvariant();
        if (await db.SignerContacts.AnyAsync(c => c.ContactCode == code))
            return (false, $"Mã danh bạ {code} đã tồn tại.", 0);

        contact.ContactCode = code;
        contact.FullName = contact.FullName.Trim();
        contact.Email = contact.Email.Trim();
        contact.PhoneNumber = contact.PhoneNumber?.Trim();
        contact.CompanyName = contact.CompanyName?.Trim();
        contact.TaxCode = contact.TaxCode?.Trim();
        contact.JobTitle = contact.JobTitle?.Trim();
        contact.ContactGroup = string.IsNullOrWhiteSpace(contact.ContactGroup) ? "Nội bộ" : contact.ContactGroup.Trim();
        contact.DefaultAuthMethod = string.IsNullOrWhiteSpace(contact.DefaultAuthMethod) ? "EmailOTP" : contact.DefaultAuthMethod.Trim();
        db.SignerContacts.Add(contact);
        await db.SaveChangesAsync();
        return (true, $"Đã thêm liên hệ {contact.FullName}.", contact.Id);
    }

    public async Task<(bool ok, string msg)> UpdateContactAsync(int id, SignerContact contact)
    {
        var ex = await db.SignerContacts.FirstOrDefaultAsync(c => c.Id == id);
        if (ex == null) return (false, "Không tìm thấy người ký trong danh bạ.");
        if (string.IsNullOrWhiteSpace(contact.FullName) || string.IsNullOrWhiteSpace(contact.Email))
            return (false, "Cần họ tên và email.");

        ex.FullName = contact.FullName.Trim();
        ex.Email = contact.Email.Trim();
        ex.PhoneNumber = contact.PhoneNumber?.Trim();
        ex.CompanyName = contact.CompanyName?.Trim();
        ex.TaxCode = contact.TaxCode?.Trim();
        ex.JobTitle = contact.JobTitle?.Trim();
        if (!string.IsNullOrWhiteSpace(contact.ContactGroup)) ex.ContactGroup = contact.ContactGroup.Trim();
        if (!string.IsNullOrWhiteSpace(contact.DefaultAuthMethod)) ex.DefaultAuthMethod = contact.DefaultAuthMethod.Trim();
        ex.DefaultCertificateId = contact.DefaultCertificateId;
        ex.IsActive = contact.IsActive;
        await db.SaveChangesAsync();
        return (true, "Đã cập nhật danh bạ người ký.");
    }

    public async Task<(bool ok, string msg)> DeleteContactAsync(int id)
    {
        var ex = await db.SignerContacts.FirstOrDefaultAsync(c => c.Id == id);
        if (ex == null) return (false, "Không tìm thấy liên hệ.");
        db.SignerContacts.Remove(ex);
        await db.SaveChangesAsync();
        return (true, "Đã xóa liên hệ khỏi danh bạ.");
    }

    // ── Orgs & Multi-Tenant CRUD ────────────────────────────────────────────
    public Task<List<Org>> OrgsAsync() => db.Orgs.IgnoreQueryFilters().AsNoTracking().OrderBy(o => o.CreatedAt).ToListAsync();

    public async Task<(bool ok, string msg, Org? org)> CreateOrgAsync(Org o)
    {
        if (string.IsNullOrWhiteSpace(o.Name)) return (false, "Cần tên tổ chức.", null);
        var code = string.IsNullOrWhiteSpace(o.Code)
            ? $"ORG-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}"
            : o.Code.Trim().ToUpperInvariant();
        var org = new Org
        {
            Code = code,
            Name = o.Name.Trim(),
            TaxCode = o.TaxCode?.Trim(),
            LegalRepresentative = o.LegalRepresentative?.Trim(),
            Address = o.Address?.Trim(),
            WebhookUrl = o.WebhookUrl?.Trim(),
            OtpChannel = string.IsNullOrWhiteSpace(o.OtpChannel) ? "Email" : o.OtpChannel.Trim(),
            ApiKey = "sign_" + Guid.NewGuid().ToString("N"),
            IsActive = true
        };
        db.Orgs.Add(org);
        await db.SaveChangesAsync();
        return (true, $"Đã tạo tổ chức {org.Name}.", org);
    }

    public async Task<(bool ok, string msg, Org? org)> UpdateOrgAsync(Guid id, Org o)
    {
        var ex = await db.Orgs.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id);
        if (ex == null) return (false, "Không tìm thấy tổ chức.", null);
        if (string.IsNullOrWhiteSpace(o.Name)) return (false, "Cần tên tổ chức.", null);
        ex.Code = string.IsNullOrWhiteSpace(o.Code) ? ex.Code : o.Code.Trim().ToUpperInvariant();
        ex.Name = o.Name.Trim();
        ex.TaxCode = o.TaxCode?.Trim();
        ex.LegalRepresentative = o.LegalRepresentative?.Trim();
        ex.Address = o.Address?.Trim();
        ex.WebhookUrl = o.WebhookUrl?.Trim();
        if (!string.IsNullOrWhiteSpace(o.OtpChannel)) ex.OtpChannel = o.OtpChannel.Trim();
        ex.IsActive = o.IsActive;
        await db.SaveChangesAsync();
        return (true, "Đã cập nhật tổ chức.", ex);
    }

    public async Task<(bool ok, string msg)> DeleteOrgAsync(Guid id)
    {
        if (id == TenantContext.DefaultOrgId) return (false, "Không thể xóa tổ chức mặc định hệ thống.");
        var ex = await db.Orgs.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id);
        if (ex == null) return (false, "Không tìm thấy tổ chức.");
        db.Orgs.Remove(ex);
        await db.SaveChangesAsync();
        return (true, "Đã xóa tổ chức.");
    }

    public async Task<(bool ok, string msg, Org? org)> RotateOrgKeyAsync(Guid id)
    {
        var ex = await db.Orgs.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id);
        if (ex == null) return (false, "Không tìm thấy tổ chức.", null);
        ex.ApiKey = "sign_" + Guid.NewGuid().ToString("N");
        await db.SaveChangesAsync();
        return (true, "Đã xoay vòng API Key mới.", ex);
    }

    // ── Dashboard & Signing Turnaround SLA BI Report ────────────────────────
    public async Task<SignDash> DashboardAsync() => new(
        await db.Certificates.CountAsync(),
        await db.Certificates.CountAsync(c => c.Status == CertStatus.Active),
        await db.SignLogs.CountAsync(),
        await db.Certificates.AsNoTracking().OrderByDescending(c => c.Id).Take(5).ToListAsync(),
        await db.SignLogs.AsNoTracking().Include(l => l.Certificate).OrderByDescending(l => l.Id).Take(6).ToListAsync());

    public async Task<object> SigningSlaBiAsync()
    {
        await ExpireOverdueEnvelopesAsync();
        var envs = await db.SignEnvelopes.AsNoTracking().Include(e => e.Signers).ThenInclude(s => s.Certificate).ToListAsync();
        var certs = await db.Certificates.AsNoTracking().ToListAsync();
        var logs = await db.SignLogs.AsNoTracking().ToListAsync();
        var verifyLogs = await db.VerifyAuditLogs.AsNoTracking().OrderByDescending(v => v.VerifiedAt).Take(10).ToListAsync();

        var issued = envs.Where(e => e.Status != EnvelopeStatus.Draft).ToList();
        var completed = envs.Where(e => e.Status == EnvelopeStatus.Completed).ToList();
        var pending = envs.Where(e => e.Status == EnvelopeStatus.Pending).ToList();
        var declined = envs.Where(e => e.Status == EnvelopeStatus.Rejected).ToList();
        var expired = envs.Where(e => e.Status == EnvelopeStatus.Expired).ToList();
        var drafts = envs.Where(e => e.Status == EnvelopeStatus.Draft).ToList();

        var turnarounds = completed
            .Where(e => e.CompletedAt.HasValue)
            .Select(e => Math.Max(0.1, (e.CompletedAt!.Value - (e.SentAt ?? e.CreatedAt)).TotalHours))
            .ToList();
        var avgTurnaroundHours = turnarounds.Count > 0 ? Math.Round(turnarounds.Average(), 1) : 0;

        var slaMetCount = completed.Count(e => !e.ExpiresAt.HasValue || (e.CompletedAt ?? e.CreatedAt) <= e.ExpiresAt.Value);
        var slaCompliancePct = completed.Count > 0 ? Math.Round(slaMetCount * 100.0 / completed.Count, 1) : 100.0;
        var completionRatePct = issued.Count > 0 ? Math.Round(completed.Count * 100.0 / issued.Count, 1) : 0;
        var declineRatePct = issued.Count > 0 ? Math.Round(declined.Count * 100.0 / issued.Count, 1) : 0;
        var expiryRatePct = issued.Count > 0 ? Math.Round(expired.Count * 100.0 / issued.Count, 1) : 0;

        var allSigners = envs.SelectMany(e => e.Signers.Select(s => new { Env = e, Signer = s })).ToList();
        var stepBottlenecks = allSigners
            .GroupBy(x => x.Signer.StepOrder)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var stepDurations = g.Where(x => x.Signer.SignedAt.HasValue)
                    .Select(x => Math.Max(0.1, (x.Signer.SignedAt!.Value - (x.Signer.ActivatedAt ?? x.Env.SentAt ?? x.Env.CreatedAt)).TotalHours))
                    .ToList();
                return new
                {
                    stepOrder = g.Key,
                    label = $"Bước {g.Key}",
                    totalSteps = g.Count(),
                    signedCount = g.Count(x => x.Signer.Status == SignerStatus.Signed),
                    pendingCount = g.Count(x => x.Signer.Status == SignerStatus.Pending),
                    rejectedCount = g.Count(x => x.Signer.Status == SignerStatus.Rejected),
                    avgWaitHours = stepDurations.Count > 0 ? Math.Round(stepDurations.Average(), 1) : 0
                };
            }).ToList();

        var signerLeaderboard = allSigners
            .GroupBy(x => string.IsNullOrWhiteSpace(x.Signer.SignerEmail) ? x.Signer.SignerName : x.Signer.SignerEmail)
            .Select(g =>
            {
                var first = g.First().Signer;
                var durations = g.Where(x => x.Signer.SignedAt.HasValue)
                    .Select(x => Math.Max(0.1, (x.Signer.SignedAt!.Value - (x.Signer.ActivatedAt ?? x.Env.SentAt ?? x.Env.CreatedAt)).TotalHours))
                    .ToList();
                return new
                {
                    signerName = first.SignerName,
                    signerEmail = first.SignerEmail,
                    totalAssigned = g.Count(),
                    signedCount = g.Count(x => x.Signer.Status == SignerStatus.Signed),
                    pendingCount = g.Count(x => x.Signer.Status == SignerStatus.Pending),
                    rejectedCount = g.Count(x => x.Signer.Status == SignerStatus.Rejected),
                    avgResponseHours = durations.Count > 0 ? Math.Round(durations.Average(), 1) : 0
                };
            })
            .OrderByDescending(x => x.signedCount).ThenBy(x => x.avgResponseHours)
            .Take(12).ToList();

        var stageDistribution = Enum.GetValues<WorkflowStage>().Select(st => new
        {
            stage = (int)st,
            label = Ui.Stage(st).text,
            css = Ui.Stage(st).css,
            count = envs.Count(e => e.WorkflowStage == st)
        }).ToList();

        var today = DateTime.UtcNow.Date;
        var certHealth = new
        {
            total = certs.Count,
            expiring7 = certs.Count(c => c.Status == CertStatus.Active && c.NotAfter.Date >= today && c.DaysUntilExpiry <= 7),
            expiring30 = certs.Count(c => c.Status == CertStatus.Active && c.DaysUntilExpiry is > 7 and <= 30),
            expiring90 = certs.Count(c => c.Status == CertStatus.Active && c.DaysUntilExpiry is > 30 and <= 90),
            healthy = certs.Count(c => c.Status == CertStatus.Active && c.DaysUntilExpiry > 90),
            expired = certs.Count(c => c.Status != CertStatus.Revoked && (c.Status == CertStatus.Expired || c.NotAfter.Date < today)),
            revoked = certs.Count(c => c.Status == CertStatus.Revoked)
        };

        var upcomingExpiries = certs
            .Where(c => c.Status == CertStatus.Revoked || c.DaysUntilExpiry <= 90)
            .OrderBy(c => c.Status == CertStatus.Revoked ? -9999 : c.DaysUntilExpiry)
            .Select(c => new
            {
                c.Id, c.Subject, c.Serial, c.ProviderName, c.NotAfter, c.DaysUntilExpiry,
                statusText = Ui.Cert(c).text, statusCss = Ui.Cert(c).css
            }).ToList();

        return new
        {
            summary = new
            {
                totalEnvelopes = envs.Count,
                draftEnvelopes = drafts.Count,
                pendingEnvelopes = pending.Count,
                completedEnvelopes = completed.Count,
                declinedEnvelopes = declined.Count,
                expiredEnvelopes = expired.Count,
                avgTurnaroundHours,
                slaCompliancePct,
                completionRatePct,
                declineRatePct,
                expiryRatePct,
                totalSignLogs = logs.Count,
                bulkSignLogs = logs.Count(l => l.ActionType == "BulkSign")
            },
            stepBottlenecks,
            signerLeaderboard,
            stageDistribution,
            certHealth,
            upcomingExpiries,
            recentVerifications = verifyLogs.Select(v => new { v.Id, v.QueryInput, v.Method, v.ResultCode, v.CertSerial, v.EnvelopeCode, v.Summary, v.VerifiedAt })
        };
    }

    public string Sha256Hex(string content)
    {
        var h = SHA256.HashData(Encoding.UTF8.GetBytes(content ?? ""));
        return Convert.ToHexString(h).ToLowerInvariant();
    }

    private async Task<string> GenSerialAsync()
    {
        for (int i = 0; i < 12; i++)
        {
            var s = Convert.ToHexString(RandomNumberGenerator.GetBytes(10)).ToLowerInvariant();
            if (!await db.Certificates.IgnoreQueryFilters().AnyAsync(x => x.Serial == s)) return s;
        }
        return Guid.NewGuid().ToString("N")[..20];
    }
}
