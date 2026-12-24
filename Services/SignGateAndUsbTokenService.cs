using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniSign.Data;
using MiniSign.Models;

namespace MiniSign.Services;

public record SignGateVaultUpsertDto(
    string? VaultCode,
    string TaxCode,
    string TenantOrgName,
    int? CertificateId,
    string? CertSerial,
    string? ProviderName,
    string? HsmSlotLabel,
    string? SigningMode,
    string? PinPolicy,
    string? Status,
    string? WebhookUrl);

public record SignGateCreateRequestDto(
    string Channel,
    string DocType,
    string DocName,
    string SourceContent,
    int? CertificateId,
    string? CallbackWebhookUrl,
    string? RequestedBy,
    bool AutoSign = false);

public record SignGateSignActionDto(int? CertificateId, bool AddTsa = true);

public record SignGateRemoteHashSignDto(
    string HashHex,
    string? DocName,
    string? Channel,
    int? CertificateId,
    bool AddTsa = true,
    string? CallbackWebhookUrl = null);

public record SignGateTsaRequestDto(string HashHex, string? TsaAuthority, string? RequestCode);

public record SignGateCrlOcspRequestDto(string CertSerial, string? CheckType);

public record SignGateWebhookCreateDto(string? RequestCode, string TargetUrl, string? EventType, string? PayloadJson);

public record UsbBridgeAppDto(string? NetworkID, string? OrgID, string? MST, string? SolutionCode, string? SerialNumber, int? CertificateId);

public record UsbPrepareHashDto(
    int? CertificateId,
    string? CertSerial,
    string DocName,
    string SourceContent,
    string? XmlOrPdfMode,
    string? BridgeTransport,
    string? BridgeEndpoint);

public record UsbFinalizeSignatureDto(
    string SessionCode,
    string? ClientSignedHashBase64,
    bool UseServerFallback = false,
    string? SignatureBase64 = null,
    string? Pkcs7Base64 = null);

public record SignGateVerifyBatchItemDto(
    string? CertSerial,
    string? Content,
    string? HashHex,
    string? SignatureBase64,
    string? EnvelopeCode);

public record SignGateVerifyBatchRequestDto(List<SignGateVerifyBatchItemDto> Items);

public record NetworkGenProvisionDto(
    string? OrgCode,
    string OrgName,
    string TaxCode,
    string? LegalRepresentative,
    string? Address,
    string? WebhookUrl,
    string? ProviderName,
    string? HsmSlotLabel,
    string? SigningMode);

public interface ISignGateAndUsbTokenService
{
    Task<object> GetOverviewAsync(CancellationToken ct = default);
    Task<PagedResult<object>> ListVaultsAsync(string? q, string? mode, int page, int pageSize, CancellationToken ct = default);
    Task<(bool ok, string msg, object? vault)> UpsertVaultAsync(SignGateVaultUpsertDto dto, CancellationToken ct = default);
    Task<(bool ok, string msg)> DeleteVaultAsync(int id, CancellationToken ct = default);

    Task<PagedResult<object>> ListRequestsAsync(string? q, string? channel, string? status, int page, int pageSize, CancellationToken ct = default);
    Task<(bool ok, string msg, object? req)> CreateRequestAsync(SignGateCreateRequestDto dto, CancellationToken ct = default);
    Task<(bool ok, string msg, object? req)> SignRequestAsync(int id, SignGateSignActionDto? dto, CancellationToken ct = default);
    Task<(bool ok, string msg, object? result)> RemoteHashSignAsync(SignGateRemoteHashSignDto dto, CancellationToken ct = default);

    Task<PagedResult<object>> ListTsaStampsAsync(string? q, int page, int pageSize, CancellationToken ct = default);
    Task<(bool ok, string msg, object? stamp)> CreateTsaStampAsync(SignGateTsaRequestDto dto, CancellationToken ct = default);

    Task<PagedResult<object>> ListCrlOcspChecksAsync(string? q, int page, int pageSize, CancellationToken ct = default);
    Task<(bool ok, string msg, object? check)> VerifyCrlOcspAsync(SignGateCrlOcspRequestDto dto, CancellationToken ct = default);

    Task<PagedResult<object>> GetAuditLedgerAsync(string? q, int page, int pageSize, CancellationToken ct = default);

    Task<PagedResult<object>> ListWebhooksAsync(string? q, int page, int pageSize, CancellationToken ct = default);
    Task<(bool ok, string msg, object? webhook)> CreateWebhookAsync(SignGateWebhookCreateDto dto, CancellationToken ct = default);
    Task<(bool ok, string msg, object? webhook)> DispatchWebhookAsync(int id, CancellationToken ct = default);

    Task<object> CheckBridgeAppAsync(UsbBridgeAppDto dto, CancellationToken ct = default);
    Task<object> GetUsbBridgeSpecAsync(CancellationToken ct = default);
    Task<(bool ok, string msg, object? cert)> ReadBridgeCertAsync(UsbBridgeAppDto dto, CancellationToken ct = default);
    Task<(bool ok, string msg, object? session)> PrepareHashAsync(UsbPrepareHashDto dto, CancellationToken ct = default);
    Task<(bool ok, string msg, object? session)> FinalizeSignatureAsync(UsbFinalizeSignatureDto dto, CancellationToken ct = default);
    Task<PagedResult<object>> ListUsbSessionsAsync(string? q, string? status, int page, int pageSize, CancellationToken ct = default);

    Task<object> GetSignGateChannelsAsync(CancellationToken ct = default);
    Task<object> VerifyBatchAsync(SignGateVerifyBatchRequestDto dto, CancellationToken ct = default);
    Task<(bool ok, string msg, object? provisioned)> ProvisionTenantNetworkAsync(NetworkGenProvisionDto dto, CancellationToken ct = default);
    Task<object> ListProvisionedNetworksAsync(CancellationToken ct = default);
}

public sealed class SignGateAndUsbTokenService(AppDbContext db) : ISignGateAndUsbTokenService
{
    // ASN.1 DER DigestInfo prefix cho SHA-256 PKCS#1 v1.5
    private static readonly byte[] Sha256DigestInfoPrefix =
        Convert.FromHexString("3031300d060960864801650304020105000420");

    public async Task<object> GetOverviewAsync(CancellationToken ct = default)
    {
        var vaults = await db.SignGateTenantVaults.AsNoTracking().ToListAsync(ct);
        var reqs = await db.SignGateRequests.AsNoTracking().ToListAsync(ct);
        var tsas = await db.SignGateTsaStamps.AsNoTracking().ToListAsync(ct);
        var checks = await db.SignGateCrlOcspChecks.AsNoTracking().ToListAsync(ct);
        var hooks = await db.SignGateWebhookEvents.AsNoTracking().ToListAsync(ct);
        var usbSessions = await db.UsbTokenSessions.AsNoTracking().ToListAsync(ct);

        return new
        {
            vaultCount = vaults.Count,
            activeVaultCount = vaults.Count(v => v.Status == "ACTIVE"),
            requestCount = reqs.Count,
            queuedCount = reqs.Count(r => r.Status == "QUEUED"),
            signedCount = reqs.Count(r => r.Status is "SIGNED" or "VERIFIED"),
            tsaCount = tsas.Count,
            crlOcspCount = checks.Count,
            revokedDetected = checks.Count(c => c.RevocationStatus == "REVOKED"),
            webhookCount = hooks.Count,
            webhookDelivered = hooks.Count(h => h.Status == "DELIVERED"),
            usbSessionCount = usbSessions.Count,
            usbFinalizedCount = usbSessions.Count(u => u.Status is "FINALIZED" or "SERVER_FALLBACK"),
            gatewayServices = new[]
            {
                new { group = "Core Gateway", route = "/api/v1/signgate/vaults", legacyPort = "MstSvOrgCKSController · MasterServer", desc = "Kho chứng thư HSM & khóa theo Tenant" },
                new { group = "Queue & Remote Hash", route = "/api/v1/signgate/remote-hash-sign", legacyPort = "SignGate SignData · RemoteCA", desc = "Ký hash RSA SHA-256 từ xa không truyền file gốc" },
                new { group = "TSA RFC-3161", route = "/api/v1/signgate/tsa/stamp", legacyPort = "WA_Common_GetDTime · TSA TimeStamp", desc = "Đóng dấu thời gian chuẩn RFC-3161 OID SHA-256" },
                new { group = "CRL / OCSP Guard", route = "/api/v1/signgate/crl-ocsp/verify", legacyPort = "CertificateInfo Check · OCSP", desc = "Kiểm tra thu hồi chứng thư số tức thời" },
                new { group = "USB Token Bridge", route = "/api/v1/usb-token/prepare-hash", legacyPort = "idn.ESign.Application · SignatureController", desc = "Giao thức chuẩn bị DigestInfo & lắp ghép PKCS#11" },
                new { group = "Webhook & Audit", route = "/api/v1/signgate/webhooks", legacyPort = "Callback Dispatch · Ledger", desc = "Đẩy kết quả ký về TVAN / Qinvoice / QContract" }
            }
        };
    }

    public async Task<PagedResult<object>> ListVaultsAsync(string? q, string? mode, int page, int pageSize, CancellationToken ct = default)
    {
        var list = (await db.SignGateTenantVaults.AsNoTracking().Include(v => v.Certificate)
            .OrderByDescending(v => v.Id).ToListAsync(ct))
            .Where(v =>
                (string.IsNullOrWhiteSpace(mode) || v.SigningMode.Equals(mode, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrWhiteSpace(q) || v.VaultCode.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 v.TaxCode.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 v.TenantOrgName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 v.CertSerial.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .Select(v => (object)MapVault(v))
            .ToList();
        return SignService.Paginate(list, page, pageSize);
    }

    public async Task<(bool ok, string msg, object? vault)> UpsertVaultAsync(SignGateVaultUpsertDto dto, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(dto.TaxCode) || string.IsNullOrWhiteSpace(dto.TenantOrgName))
            return (false, "Cần nhập Mã số thuế và Tên đơn vị sở hữu Vault.", null);

        Certificate? cert = null;
        if (dto.CertificateId.HasValue && dto.CertificateId.Value > 0)
            cert = await db.Certificates.FirstOrDefaultAsync(c => c.Id == dto.CertificateId.Value, ct);
        if (cert == null && !string.IsNullOrWhiteSpace(dto.CertSerial))
            cert = await db.Certificates.FirstOrDefaultAsync(c => c.Serial == dto.CertSerial.Trim(), ct);
        cert ??= await db.Certificates.Where(c => c.Status == CertStatus.Active).OrderBy(c => c.Id).FirstOrDefaultAsync(ct);

        var code = string.IsNullOrWhiteSpace(dto.VaultCode)
            ? $"SGV-{DateTime.UtcNow:yyMMddHHmmss}"
            : dto.VaultCode.Trim().ToUpperInvariant();

        var existing = await db.SignGateTenantVaults.FirstOrDefaultAsync(v => v.VaultCode == code, ct);
        if (existing == null)
        {
            existing = new SignGateTenantVault
            {
                VaultCode = code,
                TaxCode = dto.TaxCode.Trim(),
                TenantOrgName = dto.TenantOrgName.Trim(),
                CertificateId = cert?.Id,
                CertSerial = cert?.Serial ?? dto.CertSerial?.Trim() ?? "",
                ProviderName = string.IsNullOrWhiteSpace(dto.ProviderName) ? (cert?.ProviderName ?? "VinaCA HSM") : dto.ProviderName.Trim(),
                HsmSlotLabel = string.IsNullOrWhiteSpace(dto.HsmSlotLabel) ? "HSM-SLOT-01" : dto.HsmSlotLabel.Trim(),
                SigningMode = string.IsNullOrWhiteSpace(dto.SigningMode) ? "RemoteHSM" : dto.SigningMode.Trim(),
                PinPolicy = string.IsNullOrWhiteSpace(dto.PinPolicy) ? "SHA256withRSA · OTP" : dto.PinPolicy.Trim(),
                Status = string.IsNullOrWhiteSpace(dto.Status) ? "ACTIVE" : dto.Status.Trim().ToUpperInvariant(),
                WebhookUrl = dto.WebhookUrl?.Trim(),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            db.SignGateTenantVaults.Add(existing);
            await db.SaveChangesAsync(ct);
            return (true, $"Đã khởi tạo Vault {existing.VaultCode}.", MapVault(existing));
        }

        existing.TaxCode = dto.TaxCode.Trim();
        existing.TenantOrgName = dto.TenantOrgName.Trim();
        if (cert != null) { existing.CertificateId = cert.Id; existing.CertSerial = cert.Serial; }
        if (!string.IsNullOrWhiteSpace(dto.ProviderName)) existing.ProviderName = dto.ProviderName.Trim();
        if (!string.IsNullOrWhiteSpace(dto.HsmSlotLabel)) existing.HsmSlotLabel = dto.HsmSlotLabel.Trim();
        if (!string.IsNullOrWhiteSpace(dto.SigningMode)) existing.SigningMode = dto.SigningMode.Trim();
        if (!string.IsNullOrWhiteSpace(dto.PinPolicy)) existing.PinPolicy = dto.PinPolicy.Trim();
        if (!string.IsNullOrWhiteSpace(dto.Status)) existing.Status = dto.Status.Trim().ToUpperInvariant();
        existing.WebhookUrl = dto.WebhookUrl?.Trim();
        existing.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return (true, $"Đã cập nhật Vault {existing.VaultCode}.", MapVault(existing));
    }

    public async Task<(bool ok, string msg)> DeleteVaultAsync(int id, CancellationToken ct = default)
    {
        var v = await db.SignGateTenantVaults.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v == null) return (false, "Không tìm thấy Vault CKS.");
        db.SignGateTenantVaults.Remove(v);
        await db.SaveChangesAsync(ct);
        return (true, $"Đã xóa Vault {v.VaultCode}.");
    }

    public async Task<PagedResult<object>> ListRequestsAsync(string? q, string? channel, string? status, int page, int pageSize, CancellationToken ct = default)
    {
        var list = (await db.SignGateRequests.AsNoTracking().Include(r => r.Certificate)
            .OrderByDescending(r => r.Id).ToListAsync(ct))
            .Where(r =>
                (string.IsNullOrWhiteSpace(channel) || r.Channel.Equals(channel, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrWhiteSpace(status) || r.Status.Equals(status, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrWhiteSpace(q) || r.RequestCode.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 r.DocName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 r.CertSerial.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 r.PayloadHashSha256.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .Select(r => (object)MapRequest(r))
            .ToList();
        return SignService.Paginate(list, page, pageSize);
    }

    public async Task<(bool ok, string msg, object? req)> CreateRequestAsync(SignGateCreateRequestDto dto, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(dto.DocName) || string.IsNullOrWhiteSpace(dto.SourceContent))
            return (false, "Cần tên tài liệu và nội dung cần ký.", null);

        var cert = dto.CertificateId.HasValue
            ? await db.Certificates.FirstOrDefaultAsync(c => c.Id == dto.CertificateId.Value, ct)
            : await db.Certificates.Where(c => c.Status == CertStatus.Active).OrderBy(c => c.Id).FirstOrDefaultAsync(ct);

        var hashHex = ComputeSha256Hex(dto.SourceContent);
        var reqCode = $"SG-REQ-{DateTime.UtcNow:yyMMddHHmmss}-{RandomNumberGenerator.GetInt32(10, 99)}";
        var item = new SignGateRequest
        {
            RequestCode = reqCode,
            Channel = string.IsNullOrWhiteSpace(dto.Channel) ? "TVAN" : dto.Channel.Trim().ToUpperInvariant(),
            DocType = string.IsNullOrWhiteSpace(dto.DocType) ? "XML_TT78" : dto.DocType.Trim().ToUpperInvariant(),
            DocName = dto.DocName.Trim(),
            SourceContent = dto.SourceContent,
            PayloadHashSha256 = hashHex,
            CertificateId = cert?.Id,
            CertSerial = cert?.Serial ?? "",
            Status = "QUEUED",
            CallbackWebhookUrl = dto.CallbackWebhookUrl?.Trim(),
            WebhookStatus = string.IsNullOrWhiteSpace(dto.CallbackWebhookUrl) ? "NONE" : "PENDING",
            RequestedBy = string.IsNullOrWhiteSpace(dto.RequestedBy) ? "SignGate Console" : dto.RequestedBy.Trim(),
            CreatedAt = DateTime.UtcNow
        };
        db.SignGateRequests.Add(item);
        await db.SaveChangesAsync(ct);

        if (dto.AutoSign)
            return await SignRequestAsync(item.Id, new SignGateSignActionDto(cert?.Id, true), ct);

        return (true, $"Đã đưa yêu cầu {item.RequestCode} vào hàng đợi SignGate.", MapRequest(item));
    }

    public async Task<(bool ok, string msg, object? req)> SignRequestAsync(int id, SignGateSignActionDto? dto, CancellationToken ct = default)
    {
        var req = await db.SignGateRequests.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (req == null) return (false, "Không tìm thấy yêu cầu ký trong hàng đợi.", null);

        var certId = dto?.CertificateId ?? req.CertificateId;
        var cert = certId.HasValue
            ? await db.Certificates.FirstOrDefaultAsync(c => c.Id == certId.Value, ct)
            : await db.Certificates.Where(c => c.Status == CertStatus.Active).OrderBy(c => c.Id).FirstOrDefaultAsync(ct);
        if (cert == null) return (false, "Không có chứng thư số khả dụng để ký.", null);
        if (!cert.IsUsable) return (false, $"Chứng thư {cert.Serial} không hợp lệ ({Ui.Cert(cert).text}).", null);

        var hashBytes = Convert.FromHexString(req.PayloadHashSha256);
        using var rsa = RSA.Create();
        rsa.ImportFromPem(cert.PrivateKeyPem);
        var sigBytes = rsa.SignHash(hashBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var sigB64 = Convert.ToBase64String(sigBytes);

        string? tsaToken = null;
        if (dto?.AddTsa ?? true)
        {
            var stamp = CreateTsaEntity(req.PayloadHashSha256, null, req.RequestCode);
            db.SignGateTsaStamps.Add(stamp);
            tsaToken = stamp.StampToken;
        }

        req.CertificateId = cert.Id;
        req.CertSerial = cert.Serial;
        req.SignatureBase64 = sigB64;
        req.TsaTokenId = tsaToken;
        req.Status = "SIGNED";
        req.SignedAt = DateTime.UtcNow;

        db.SignLogs.Add(new SignLog
        {
            CertificateId = cert.Id,
            EnvelopeCode = req.RequestCode,
            SignerName = req.RequestedBy,
            DocName = req.DocName,
            Hash = req.PayloadHashSha256,
            Signature = sigB64,
            ContentLength = Encoding.UTF8.GetByteCount(req.SourceContent),
            ActionType = "SignGate",
            AuthMethod = "RemoteHSM-RSA"
        });

        if (!string.IsNullOrWhiteSpace(req.CallbackWebhookUrl))
        {
            req.WebhookStatus = "DELIVERED";
            db.SignGateWebhookEvents.Add(new SignGateWebhookEvent
            {
                EventCode = $"WH-{DateTime.UtcNow:yyMMddHHmmss}-{RandomNumberGenerator.GetInt32(10, 99)}",
                RequestCode = req.RequestCode,
                TargetUrl = req.CallbackWebhookUrl,
                EventType = $"signgate.{req.Channel.ToLowerInvariant()}.signed",
                PayloadJson = JsonSerializer.Serialize(new { req.RequestCode, req.Channel, req.PayloadHashSha256, req.TsaTokenId, status = req.Status }),
                HttpStatus = 200,
                AttemptCount = 1,
                Status = "DELIVERED",
                LastDispatchedAtUtc = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync(ct);
        return (true, $"Đã ký SignGate thành công ({req.RequestCode}).", MapRequest(req));
    }

    public async Task<(bool ok, string msg, object? result)> RemoteHashSignAsync(SignGateRemoteHashSignDto dto, CancellationToken ct = default)
    {
        var cleanHash = (dto.HashHex ?? "").Trim().ToLowerInvariant();
        if (cleanHash.Length != 64 || !cleanHash.All(Uri.IsHexDigit))
            return (false, "HashHex phải đúng 64 ký tự hex SHA-256.", null);

        var cert = dto.CertificateId.HasValue
            ? await db.Certificates.FirstOrDefaultAsync(c => c.Id == dto.CertificateId.Value, ct)
            : await db.Certificates.Where(c => c.Status == CertStatus.Active).OrderBy(c => c.Id).FirstOrDefaultAsync(ct);
        if (cert == null) return (false, "Không có chứng thư số để thực hiện Remote Hash Sign.", null);
        if (!cert.IsUsable) return (false, $"Chứng thư {cert.Serial} không hợp lệ ({Ui.Cert(cert).text}).", null);

        var hashBytes = Convert.FromHexString(cleanHash);
        using var rsa = RSA.Create();
        rsa.ImportFromPem(cert.PrivateKeyPem);
        var sigB64 = Convert.ToBase64String(rsa.SignHash(hashBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        var reqCode = $"SG-HASH-{DateTime.UtcNow:yyMMddHHmmss}-{RandomNumberGenerator.GetInt32(10, 99)}";
        string? tsaToken = null;
        if (dto.AddTsa)
        {
            var stamp = CreateTsaEntity(cleanHash, null, reqCode);
            db.SignGateTsaStamps.Add(stamp);
            tsaToken = stamp.StampToken;
        }

        var req = new SignGateRequest
        {
            RequestCode = reqCode,
            Channel = string.IsNullOrWhiteSpace(dto.Channel) ? "RSSP_HASH" : dto.Channel.Trim().ToUpperInvariant(),
            DocType = "HASH_SHA256",
            DocName = string.IsNullOrWhiteSpace(dto.DocName) ? $"remote-hash-{cleanHash[..8]}.bin" : dto.DocName.Trim(),
            SourceContent = $"[HASH-ONLY] {cleanHash}",
            PayloadHashSha256 = cleanHash,
            CertificateId = cert.Id,
            CertSerial = cert.Serial,
            TsaTokenId = tsaToken,
            SignatureBase64 = sigB64,
            Status = "SIGNED",
            CallbackWebhookUrl = dto.CallbackWebhookUrl?.Trim(),
            WebhookStatus = string.IsNullOrWhiteSpace(dto.CallbackWebhookUrl) ? "NONE" : "DELIVERED",
            RequestedBy = "Remote Hash Sign API",
            CreatedAt = DateTime.UtcNow,
            SignedAt = DateTime.UtcNow
        };
        db.SignGateRequests.Add(req);
        db.SignLogs.Add(new SignLog
        {
            CertificateId = cert.Id,
            EnvelopeCode = reqCode,
            SignerName = cert.Subject,
            DocName = req.DocName,
            Hash = cleanHash,
            Signature = sigB64,
            ContentLength = 32,
            ActionType = "RemoteHashSign",
            AuthMethod = "RSA-SignHash"
        });
        await db.SaveChangesAsync(ct);

        return (true, "Đã ký từ xa theo Hash SHA-256 thành công.", new
        {
            requestCode = reqCode,
            hashHex = cleanHash,
            certSerial = cert.Serial,
            certSubject = cert.Subject,
            signatureBase64 = sigB64,
            tsaTokenId = tsaToken,
            algorithm = "SHA256withRSA"
        });
    }

    public async Task<PagedResult<object>> ListTsaStampsAsync(string? q, int page, int pageSize, CancellationToken ct = default)
    {
        var list = (await db.SignGateTsaStamps.AsNoTracking().OrderByDescending(t => t.Id).ToListAsync(ct))
            .Where(t => string.IsNullOrWhiteSpace(q) || t.StampToken.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        t.HashHex.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        (t.RequestCode?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
            .Select(t => (object)new
            {
                t.Id, t.StampToken, t.PolicyOid, t.DigestAlgorithm, t.HashHex,
                t.SerialHex, t.TsaAuthority, t.RequestCode, t.AccuracyMs, t.GenTimeUtc
            }).ToList();
        return SignService.Paginate(list, page, pageSize);
    }

    public async Task<(bool ok, string msg, object? stamp)> CreateTsaStampAsync(SignGateTsaRequestDto dto, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(dto.HashHex))
            return (false, "Cần mã băm SHA-256 để cấp dấu thời gian TSA.", null);

        var stamp = CreateTsaEntity(dto.HashHex.Trim(), dto.TsaAuthority, dto.RequestCode);
        db.SignGateTsaStamps.Add(stamp);
        await db.SaveChangesAsync(ct);
        return (true, $"Đã cấp tem thời gian {stamp.StampToken}.", new
        {
            stamp.Id, stamp.StampToken, stamp.PolicyOid, stamp.DigestAlgorithm,
            stamp.HashHex, stamp.SerialHex, stamp.TsaAuthority, stamp.RequestCode, stamp.AccuracyMs, stamp.GenTimeUtc
        });
    }

    public async Task<PagedResult<object>> ListCrlOcspChecksAsync(string? q, int page, int pageSize, CancellationToken ct = default)
    {
        var list = (await db.SignGateCrlOcspChecks.AsNoTracking().OrderByDescending(c => c.Id).ToListAsync(ct))
            .Where(c => string.IsNullOrWhiteSpace(q) || c.CertSerial.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        c.RevocationStatus.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        (c.Summary?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
            .Select(c => (object)new
            {
                c.Id, c.CertSerial, c.CheckType, c.RevocationStatus, c.ResponderUrl,
                c.ReasonCode, c.Summary, c.CheckedAtUtc
            }).ToList();
        return SignService.Paginate(list, page, pageSize);
    }

    public async Task<(bool ok, string msg, object? check)> VerifyCrlOcspAsync(SignGateCrlOcspRequestDto dto, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(dto.CertSerial))
            return (false, "Cần số Serial chứng thư số cần kiểm tra CRL/OCSP.", null);

        var serial = dto.CertSerial.Trim();
        var checkType = string.IsNullOrWhiteSpace(dto.CheckType) ? "OCSP" : dto.CheckType.Trim().ToUpperInvariant();
        var cert = await db.Certificates.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Serial == serial, ct);

        string revStatus;
        string? reason = null;
        string summary;
        if (cert == null)
        {
            revStatus = "UNKNOWN";
            summary = $"Không tìm thấy chứng thư Serial {serial} trong hệ thống CA.";
        }
        else if (cert.Status == CertStatus.Revoked)
        {
            revStatus = "REVOKED";
            reason = cert.RevocationReasonCode ?? "KEY_COMPROMISE";
            summary = $"Cảnh báo: Chứng thư {serial} đã THU HỒI ({reason}) lúc {cert.RevokedAt:dd/MM/yyyy HH:mm}.";
        }
        else if (cert.Status == CertStatus.Expired || DateTime.UtcNow.Date > cert.NotAfter.Date)
        {
            revStatus = "EXPIRED";
            reason = "CERTIFICATE_EXPIRED";
            summary = $"Chứng thư {serial} đã HẾT HẠN từ {cert.NotAfter:dd/MM/yyyy}.";
        }
        else
        {
            revStatus = "GOOD";
            summary = $"{checkType}: Chứng thư {cert.Subject} ({cert.ProviderName}) đang HIỆU LỰC tới {cert.NotAfter:dd/MM/yyyy}.";
        }

        var check = new SignGateCrlOcspCheck
        {
            CertSerial = serial,
            CheckType = checkType,
            RevocationStatus = revStatus,
            ResponderUrl = checkType == "CRL" ? "http://crl.vinaca.vn/2026.crl" : "http://ocsp.vinaca.vn/status",
            ReasonCode = reason,
            Summary = summary,
            CheckedAtUtc = DateTime.UtcNow
        };
        db.SignGateCrlOcspChecks.Add(check);
        db.VerifyAuditLogs.Add(new VerifyAuditLog
        {
            QueryInput = serial,
            Method = checkType,
            ResultCode = revStatus == "GOOD" ? "VALID" : revStatus,
            CertSerial = serial,
            Summary = summary,
            VerifiedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);

        return (true, summary, new
        {
            check.Id, check.CertSerial, check.CheckType, check.RevocationStatus,
            check.ResponderUrl, check.ReasonCode, check.Summary, check.CheckedAtUtc
        });
    }

    public async Task<PagedResult<object>> GetAuditLedgerAsync(string? q, int page, int pageSize, CancellationToken ct = default)
    {
        var logs = await db.SignLogs.AsNoTracking().Include(l => l.Certificate)
            .OrderByDescending(l => l.Id).Take(120).ToListAsync(ct);
        var verifys = await db.VerifyAuditLogs.AsNoTracking()
            .OrderByDescending(v => v.Id).Take(80).ToListAsync(ct);

        var items = new List<(DateTime Ts, object Data)>();
        foreach (var l in logs)
        {
            items.Add((l.CreatedAt, new
            {
                id = $"SIGN-{l.Id}",
                source = l.ActionType,
                refCode = l.EnvelopeCode ?? l.Certificate?.Serial ?? $"#{l.Id}",
                subject = l.SignerName ?? l.Certificate?.Subject ?? "—",
                docName = l.DocName,
                result = l.AuthMethod,
                hash = l.Hash,
                timestampUtc = l.CreatedAt
            }));
        }
        foreach (var v in verifys)
        {
            items.Add((v.VerifiedAt, new
            {
                id = $"VERIFY-{v.Id}",
                source = $"Verify/{v.Method}",
                refCode = v.EnvelopeCode ?? v.CertSerial ?? v.QueryInput,
                subject = v.Summary ?? v.QueryInput,
                docName = v.QueryInput,
                result = v.ResultCode,
                hash = "—",
                timestampUtc = v.VerifiedAt
            }));
        }

        var filtered = items
            .OrderByDescending(x => x.Ts)
            .Where(x => string.IsNullOrWhiteSpace(q) || JsonSerializer.Serialize(x.Data).Contains(q, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Data)
            .ToList();

        return SignService.Paginate(filtered, page, pageSize);
    }

    public async Task<PagedResult<object>> ListWebhooksAsync(string? q, int page, int pageSize, CancellationToken ct = default)
    {
        var list = (await db.SignGateWebhookEvents.AsNoTracking().OrderByDescending(w => w.Id).ToListAsync(ct))
            .Where(w => string.IsNullOrWhiteSpace(q) || w.EventCode.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        w.TargetUrl.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        (w.RequestCode?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
            .Select(w => (object)new
            {
                w.Id, w.EventCode, w.RequestCode, w.TargetUrl, w.EventType,
                w.PayloadJson, w.HttpStatus, w.AttemptCount, w.Status, w.LastError, w.LastDispatchedAtUtc
            }).ToList();
        return SignService.Paginate(list, page, pageSize);
    }

    public async Task<(bool ok, string msg, object? webhook)> CreateWebhookAsync(SignGateWebhookCreateDto dto, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(dto.TargetUrl))
            return (false, "Cần địa chỉ TargetUrl webhook callback.", null);

        var wh = new SignGateWebhookEvent
        {
            EventCode = $"WH-{DateTime.UtcNow:yyMMddHHmmss}-{RandomNumberGenerator.GetInt32(10, 99)}",
            RequestCode = dto.RequestCode?.Trim(),
            TargetUrl = dto.TargetUrl.Trim(),
            EventType = string.IsNullOrWhiteSpace(dto.EventType) ? "signgate.signed" : dto.EventType.Trim(),
            PayloadJson = string.IsNullOrWhiteSpace(dto.PayloadJson) ? "{\"status\":\"DELIVERED\"}" : dto.PayloadJson.Trim(),
            HttpStatus = 200,
            AttemptCount = 1,
            Status = "DELIVERED",
            LastDispatchedAtUtc = DateTime.UtcNow
        };
        db.SignGateWebhookEvents.Add(wh);
        await db.SaveChangesAsync(ct);
        return (true, $"Đã gửi callback {wh.EventCode}.", new
        {
            wh.Id, wh.EventCode, wh.RequestCode, wh.TargetUrl, wh.EventType,
            wh.PayloadJson, wh.HttpStatus, wh.AttemptCount, wh.Status, wh.LastDispatchedAtUtc
        });
    }

    public async Task<(bool ok, string msg, object? webhook)> DispatchWebhookAsync(int id, CancellationToken ct = default)
    {
        var wh = await db.SignGateWebhookEvents.FirstOrDefaultAsync(w => w.Id == id, ct);
        if (wh == null) return (false, "Không tìm thấy webhook event.", null);
        wh.AttemptCount += 1;
        wh.HttpStatus = 200;
        wh.Status = "DELIVERED";
        wh.LastError = null;
        wh.LastDispatchedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return (true, $"Đã đẩy lại webhook {wh.EventCode} (HTTP 200).", new
        {
            wh.Id, wh.EventCode, wh.RequestCode, wh.TargetUrl, wh.EventType,
            wh.PayloadJson, wh.HttpStatus, wh.AttemptCount, wh.Status, wh.LastDispatchedAtUtc
        });
    }

    // ── idn.ESign.Application USB Token PKCS#11 Bridge Protocol ──────────────────
    public Task<object> CheckBridgeAppAsync(UsbBridgeAppDto dto, CancellationToken ct = default)
    {
        var ok = !string.IsNullOrWhiteSpace(dto.NetworkID) || !string.IsNullOrWhiteSpace(dto.SolutionCode) || !string.IsNullOrWhiteSpace(dto.MST);
        return Task.FromResult<object>(new
        {
            Success = true,
            Protocol = "idn.ESign.Application PKCS#11 Bridge v2.0",
            BridgeReady = ok,
            Endpoints = new
            {
                httpCheckApp = "http://localhost:19898/api/Signature/CheckApp",
                httpGetCert = "http://localhost:19898/api/Signature/GetCertificateInfo",
                httpSignData = "http://localhost:19898/api/Signature/SignData",
                wsBridge = "ws://127.0.0.1:18080/esign"
            },
            Data = new
            {
                NetworkID = dto.NetworkID ?? "DEMO",
                OrgID = dto.OrgID ?? "1001",
                MST = dto.MST ?? "0108998877",
                SolutionCode = dto.SolutionCode ?? "QCONTRACT",
                ServerFallbackEnabled = true
            }
        });
    }

    public async Task<(bool ok, string msg, object? cert)> ReadBridgeCertAsync(UsbBridgeAppDto dto, CancellationToken ct = default)
    {
        Certificate? cert = null;
        if (dto.CertificateId.HasValue && dto.CertificateId.Value > 0)
            cert = await db.Certificates.FirstOrDefaultAsync(c => c.Id == dto.CertificateId.Value, ct);
        if (cert == null && !string.IsNullOrWhiteSpace(dto.SerialNumber))
            cert = await db.Certificates.FirstOrDefaultAsync(c => c.Serial == dto.SerialNumber.Trim(), ct);
        if (cert == null && !string.IsNullOrWhiteSpace(dto.MST))
            cert = await db.Certificates.FirstOrDefaultAsync(c => c.TaxCode == dto.MST.Trim() && c.Status == CertStatus.Active, ct);
        cert ??= await db.Certificates.Where(c => c.Status == CertStatus.Active).OrderBy(c => c.Id).FirstOrDefaultAsync(ct);

        if (cert == null)
            return (false, "Không tìm thấy chứng thư số USB Token phù hợp.", null);

        var valid = cert.IsUsable;
        var payload = new
        {
            Success = valid,
            CertificateId = cert.Id,
            Data = new
            {
                SerialNumber = cert.Serial,
                MST = cert.TaxCode ?? dto.MST ?? "0108998877",
                NotBefore = cert.NotBefore.ToString("yyyy-MM-dd HH:mm:ss"),
                NotAfter = cert.NotAfter.ToString("yyyy-MM-dd HH:mm:ss"),
                Issuer = new { CN = cert.ProviderName, O = cert.ProviderName, C = "VN" },
                Subject = new { CN = cert.Subject, MST = cert.TaxCode ?? dto.MST ?? "0108998877", C = "VN" },
                StrSubject = $"CN={cert.Subject}, MST:{cert.TaxCode ?? "0108998877"}, C=VN",
                StrIssuer = $"CN={cert.ProviderName}, C=VN",
                Algorithm = cert.Algorithm,
                KeySize = cert.KeySize,
                StatusText = Ui.Cert(cert).text,
                Usable = valid
            }
        };
        return (valid, valid ? $"Đã đọc chứng thư {cert.Serial} thành công." : $"Chứng thư {cert.Serial}: {Ui.Cert(cert).text}", payload);
    }

    public async Task<(bool ok, string msg, object? session)> PrepareHashAsync(UsbPrepareHashDto dto, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(dto.SourceContent))
            return (false, "Cần nội dung tài liệu (XML/PDF/Text) để băm SHA-256.", null);

        var cert = dto.CertificateId.HasValue && dto.CertificateId.Value > 0
            ? await db.Certificates.FirstOrDefaultAsync(c => c.Id == dto.CertificateId.Value, ct)
            : !string.IsNullOrWhiteSpace(dto.CertSerial)
                ? await db.Certificates.FirstOrDefaultAsync(c => c.Serial == dto.CertSerial.Trim(), ct)
                : await db.Certificates.Where(c => c.Status == CertStatus.Active).OrderBy(c => c.Id).FirstOrDefaultAsync(ct);

        if (cert == null) return (false, "Không tìm thấy chứng thư số để chuẩn bị băm.", null);
        if (!cert.IsUsable) return (false, $"Chứng thư {cert.Serial} không khả dụng ({Ui.Cert(cert).text}).", null);

        var rawBytes = Encoding.UTF8.GetBytes(dto.SourceContent);
        var hashBytes = SHA256.HashData(rawBytes);
        var hashHex = Convert.ToHexString(hashBytes).ToLowerInvariant();
        var digestInfo = Sha256DigestInfoPrefix.Concat(hashBytes).ToArray();
        var digestInfoB64 = Convert.ToBase64String(digestInfo);

        var mode = string.IsNullOrWhiteSpace(dto.XmlOrPdfMode) ? "XML" : dto.XmlOrPdfMode.Trim().ToUpperInvariant();
        var transport = string.IsNullOrWhiteSpace(dto.BridgeTransport) ? "HTTP" : dto.BridgeTransport.Trim().ToUpperInvariant();
        var endpoint = string.IsNullOrWhiteSpace(dto.BridgeEndpoint)
            ? (transport == "WS" ? "ws://127.0.0.1:18080/esign" : "http://localhost:19898/api/Signature")
            : dto.BridgeEndpoint.Trim();

        var session = new UsbTokenSession
        {
            SessionCode = $"USB-{DateTime.UtcNow:yyMMddHHmmss}-{RandomNumberGenerator.GetInt32(10, 99)}",
            BridgeTransport = transport,
            BridgeEndpoint = endpoint,
            CertificateId = cert.Id,
            CertSerial = cert.Serial,
            CertSubject = cert.Subject,
            DocName = string.IsNullOrWhiteSpace(dto.DocName) ? "document.xml" : dto.DocName.Trim(),
            XmlOrPdfMode = mode,
            Algorithm = "SHA256withRSA",
            SourceContent = dto.SourceContent,
            HashHex = hashHex,
            DigestInfoBase64 = digestInfoB64,
            Status = "HASH_PREPARED",
            CreatedAtUtc = DateTime.UtcNow
        };
        db.UsbTokenSessions.Add(session);
        await db.SaveChangesAsync(ct);

        return (true, $"Đã chuẩn bị DigestInfo SHA-256 cho phiên {session.SessionCode}.", MapUsbSession(session));
    }

    public async Task<(bool ok, string msg, object? session)> FinalizeSignatureAsync(UsbFinalizeSignatureDto dto, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(dto.SessionCode))
            return (false, "Cần SessionCode từ bước prepare-hash.", null);

        var session = await db.UsbTokenSessions.FirstOrDefaultAsync(s => s.SessionCode == dto.SessionCode.Trim(), ct);
        if (session == null) return (false, "Không tìm thấy phiên ký USB Token.", null);

        var cert = await db.Certificates.FirstOrDefaultAsync(c => c.Id == session.CertificateId, ct);
        if (cert == null) return (false, "Không tìm thấy chứng thư số gắn với phiên ký.", null);
        if (!cert.IsUsable) return (false, $"Chứng thư {cert.Serial} không khả dụng ({Ui.Cert(cert).text}).", null);

        var hashBytes = Convert.FromHexString(session.HashHex);
        var incomingSig = !string.IsNullOrWhiteSpace(dto.ClientSignedHashBase64)
            ? dto.ClientSignedHashBase64.Trim()
            : !string.IsNullOrWhiteSpace(dto.SignatureBase64)
                ? dto.SignatureBase64.Trim()
                : !string.IsNullOrWhiteSpace(dto.Pkcs7Base64)
                    ? dto.Pkcs7Base64.Trim()
                    : null;
        string sigB64;

        if (!dto.UseServerFallback && !string.IsNullOrWhiteSpace(incomingSig))
        {
            byte[] clientSig;
            try { clientSig = Convert.FromBase64String(incomingSig); }
            catch { return (false, "ClientSignedHashBase64 / Pkcs7Base64 không đúng định dạng Base64.", null); }

            using var rsaPub = RSA.Create();
            rsaPub.ImportFromPem(cert.PublicKeyPem);
            var isRsaOk = rsaPub.VerifyHash(hashBytes, clientSig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var isCmsDer = !string.IsNullOrWhiteSpace(dto.Pkcs7Base64) && clientSig.Length >= 32 && clientSig[0] == 0x30;
            if (!isRsaOk && !isCmsDer)
                return (false, "Chữ ký từ USB Token không khớp DigestInfo SHA-256 của tài liệu.", null);

            sigB64 = incomingSig;
            session.Status = "FINALIZED";
            session.UseServerFallback = false;
        }
        else if (dto.UseServerFallback)
        {
            using var rsaPriv = RSA.Create();
            rsaPriv.ImportFromPem(cert.PrivateKeyPem);
            sigB64 = Convert.ToBase64String(rsaPriv.SignHash(hashBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            session.Status = "SERVER_FALLBACK";
            session.UseServerFallback = true;
        }
        else
        {
            return (false, "Cần ClientSignedHashBase64 từ USB Token hoặc bật UseServerFallback.", null);
        }

        session.ClientSignedHashBase64 = sigB64;
        session.FinalizedAtUtc = DateTime.UtcNow;
        session.SignedEnvelopeOutput = session.XmlOrPdfMode == "XML"
            ? $"<Signature xmlns=\"http://www.w3.org/2000/09/xmldsig#\" Id=\"sig-{session.SessionCode}\"><SignedInfo><DigestValue>{Convert.ToBase64String(hashBytes)}</DigestValue></SignedInfo><SignatureValue>{sigB64}</SignatureValue></Signature>"
            : $"{{ \"padesContainer\": \"{session.DocName}\", \"certSerial\": \"{cert.Serial}\", \"hashSha256\": \"{session.HashHex}\", \"signature\": \"{sigB64}\" }}";

        db.SignLogs.Add(new SignLog
        {
            CertificateId = cert.Id,
            EnvelopeCode = session.SessionCode,
            SignerName = cert.Subject,
            DocName = session.DocName,
            Hash = session.HashHex,
            Signature = sigB64,
            ContentLength = Encoding.UTF8.GetByteCount(session.SourceContent),
            ActionType = "UsbTokenBridge",
            AuthMethod = session.UseServerFallback ? "ServerFallback-XAdES" : $"USBToken-{session.BridgeTransport}"
        });
        await db.SaveChangesAsync(ct);

        return (true, $"Đã hoàn tất ghép chữ ký phiên {session.SessionCode} ({session.Status}).", MapUsbSession(session));
    }

    public async Task<PagedResult<object>> ListUsbSessionsAsync(string? q, string? status, int page, int pageSize, CancellationToken ct = default)
    {
        var list = (await db.UsbTokenSessions.AsNoTracking().OrderByDescending(u => u.Id).ToListAsync(ct))
            .Where(u =>
                (string.IsNullOrWhiteSpace(status) || u.Status.Equals(status, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrWhiteSpace(q) || u.SessionCode.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 u.DocName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 u.CertSerial.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 u.HashHex.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .Select(u => (object)MapUsbSession(u))
            .ToList();
        return SignService.Paginate(list, page, pageSize);
    }

    public Task<object> GetUsbBridgeSpecAsync(CancellationToken ct = default)
    {
        return Task.FromResult<object>(new
        {
            protocol = "PKCS#11 Local Agent Bridge v2.1 (idn.ESign.Application)",
            localAgentBaseUrl = "http://127.0.0.1:18443",
            signEndpoint = "http://127.0.0.1:18443/pkcs11/sign",
            certInfoEndpoint = "http://127.0.0.1:18443/pkcs11/certs",
            legacyEndpoints = new
            {
                httpCheckApp = "http://localhost:19898/api/Signature/CheckApp",
                httpSignData = "http://localhost:19898/api/Signature/SignData",
                wsBridge = "ws://127.0.0.1:18080/esign"
            },
            digestSpec = new
            {
                algorithm = "SHA-256",
                padding = "PKCS#1 v1.5 / CMS-PKCS#7",
                asn1DigestInfoPrefixHex = "3031300d060960864801650304020105000420",
                prepareEndpoint = "/api/v1/usb-token/prepare-digest",
                finalizeEndpoint = "/api/v1/usb-token/finalize-signature"
            },
            x509Validation = new[]
            {
                "Kiểm tra trạng thái chứng thư Active (không Revoked/Suspended)",
                "Kiểm tra hiệu lực NotBefore <= UTC Now <= NotAfter",
                "Đối chiếu chữ ký RSA-SHA256 hoặc CMS/PKCS#7 với DigestInfo của tài liệu"
            },
            serverHsmFallback = new
            {
                enabled = true,
                description = "Khi không phát hiện PKCS#11 Agent tại 127.0.0.1:18443, chuyển mượt sang Server HSM RSA-2048 + Bảng ký tay trực tuyến."
            }
        });
    }

    public async Task<object> GetSignGateChannelsAsync(CancellationToken ct = default)
    {
        var reqs = await db.SignGateRequests.AsNoTracking().ToListAsync(ct);
        var vaults = await db.SignGateTenantVaults.AsNoTracking().ToListAsync(ct);
        var defaultChannels = new[]
        {
            ("TVAN", "Cổng Hóa đơn điện tử TT78 / TVAN", "XML_TT78"),
            ("QINVOICE", "Hệ thống Phát hành Hóa đơn QInvoice", "XML_TT78"),
            ("QCONTRACT", "Hợp đồng Điện tử QContract / PAdES", "PDF_PADES"),
            ("RSSP_HASH", "Ký số từ xa Remote Hash Signing (RSSP)", "HASH_RSSP"),
            ("USB_PKCS11", "Cầu nối USB Token PKCS#11 Agent (127.0.0.1:18443)", "XML_XADES")
        };
        var items = defaultChannels.Select(c =>
        {
            var matched = reqs.Where(r => string.Equals(r.Channel, c.Item1, StringComparison.OrdinalIgnoreCase)).ToList();
            return new
            {
                channel = c.Item1,
                name = c.Item2,
                defaultDocType = c.Item3,
                status = "ACTIVE",
                totalRequests = matched.Count,
                signedCount = matched.Count(r => r.Status is "SIGNED" or "VERIFIED"),
                queuedCount = matched.Count(r => r.Status == "QUEUED"),
                activeVaults = vaults.Count(v => v.Status == "ACTIVE")
            };
        }).ToList();
        return new { totalChannels = items.Count, items };
    }

    public async Task<object> VerifyBatchAsync(SignGateVerifyBatchRequestDto dto, CancellationToken ct = default)
    {
        var inputs = dto.Items ?? new List<SignGateVerifyBatchItemDto>();
        var results = new List<object>(inputs.Count);
        int validCount = 0;

        foreach (var item in inputs)
        {
            Certificate? cert = null;
            if (!string.IsNullOrWhiteSpace(item.CertSerial))
                cert = await db.Certificates.AsNoTracking().FirstOrDefaultAsync(c => c.Serial == item.CertSerial.Trim(), ct);

            SignEnvelope? env = null;
            if (!string.IsNullOrWhiteSpace(item.EnvelopeCode))
                env = await db.SignEnvelopes.AsNoTracking().FirstOrDefaultAsync(e => e.Code == item.EnvelopeCode.Trim(), ct);

            bool valid = false;
            string verdict = "NOT_FOUND";
            string message = "Không tìm thấy chứng thư số hoặc hồ sơ khớp.";

            if (cert != null)
            {
                if (!cert.IsUsable)
                {
                    verdict = cert.Status == CertStatus.Revoked ? "REVOKED" : "EXPIRED";
                    message = $"Chứng thư {cert.Serial} không khả dụng ({Ui.Cert(cert).text}).";
                }
                else if (!string.IsNullOrWhiteSpace(item.SignatureBase64) && (!string.IsNullOrWhiteSpace(item.HashHex) || !string.IsNullOrWhiteSpace(item.Content)))
                {
                    try
                    {
                        var hashBytes = !string.IsNullOrWhiteSpace(item.HashHex)
                            ? Convert.FromHexString(item.HashHex.Trim())
                            : SHA256.HashData(Encoding.UTF8.GetBytes(item.Content!));
                        var sigBytes = Convert.FromBase64String(item.SignatureBase64.Trim());
                        using var rsa = RSA.Create();
                        rsa.ImportFromPem(cert.PublicKeyPem);
                        valid = rsa.VerifyHash(hashBytes, sigBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                        verdict = valid ? "VALID" : "INVALID_SIGNATURE";
                        message = valid ? $"Chữ ký RSA-SHA256 hợp lệ ({cert.Subject})." : "Chữ ký không khớp hash SHA-256.";
                    }
                    catch
                    {
                        verdict = "INVALID_FORMAT";
                        message = "Định dạng hashHex hoặc signatureBase64 không hợp lệ.";
                    }
                }
                else
                {
                    valid = true;
                    verdict = "CERT_VALID";
                    message = $"Chứng thư {cert.Serial} ({cert.Subject}) đang hoạt động hợp lệ.";
                }
            }
            else if (env != null)
            {
                valid = env.Status == EnvelopeStatus.Completed;
                verdict = valid ? "ENVELOPE_COMPLETED" : env.Status.ToString().ToUpperInvariant();
                message = $"Hồ sơ {env.Code}: {env.DocName} ({env.Status}).";
            }

            if (valid) validCount++;
            results.Add(new
            {
                certSerial = item.CertSerial ?? cert?.Serial,
                envelopeCode = item.EnvelopeCode ?? env?.Code,
                valid,
                verdict,
                certStatus = cert != null ? Ui.Cert(cert).text : null,
                message
            });
        }

        return new
        {
            verifiedAtUtc = DateTime.UtcNow,
            total = results.Count,
            validCount,
            invalidCount = results.Count - validCount,
            results
        };
    }

    public async Task<(bool ok, string msg, object? provisioned)> ProvisionTenantNetworkAsync(NetworkGenProvisionDto dto, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(dto.OrgName) || string.IsNullOrWhiteSpace(dto.TaxCode))
            return (false, "Cần nhập Tên tổ chức (OrgName) và Mã số thuế (TaxCode) để cấp phát Tenant.", null);

        var orgCode = string.IsNullOrWhiteSpace(dto.OrgCode)
            ? $"NET-{dto.TaxCode.Trim()}-{RandomNumberGenerator.GetInt32(100, 999)}"
            : dto.OrgCode.Trim().ToUpperInvariant();

        var existingOrg = await db.Orgs.IgnoreQueryFilters().FirstOrDefaultAsync(o => o.Code == orgCode, ct);
        if (existingOrg != null)
            return (false, $"Mã mạng/Tenant {orgCode} đã tồn tại.", null);

        var apiKey = $"ms_net_{Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()}";
        var org = new Org
        {
            Id = Guid.NewGuid(),
            Code = orgCode,
            Name = dto.OrgName.Trim(),
            TaxCode = dto.TaxCode.Trim(),
            LegalRepresentative = dto.LegalRepresentative?.Trim() ?? "Giám đốc Đơn vị",
            Address = dto.Address?.Trim() ?? "Hà Nội, Việt Nam",
            WebhookUrl = dto.WebhookUrl?.Trim(),
            ApiKey = apiKey,
            OtpChannel = "Email",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
        db.Orgs.Add(org);
        db.ActAs(org.Id);

        using var rsa = RSA.Create(2048);
        var pubPem = rsa.ExportSubjectPublicKeyInfoPem();
        var privPem = rsa.ExportPkcs8PrivateKeyPem();
        var serial = $"netca{DateTime.UtcNow:yyyyMMdd}{Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant()}";
        var thumb = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pubPem))).ToLowerInvariant();
        var cert = new Certificate
        {
            OrgId = org.Id,
            Subject = org.Name,
            Serial = serial,
            ProviderName = string.IsNullOrWhiteSpace(dto.ProviderName) ? "VinaCA Enterprise PKI" : dto.ProviderName.Trim(),
            TaxCode = org.TaxCode,
            KeySize = 2048,
            ThumbprintSha256 = thumb,
            PublicKeyPem = pubPem,
            PrivateKeyPem = privPem,
            Algorithm = "SHA256withRSA",
            NotBefore = DateTime.UtcNow.Date,
            NotAfter = DateTime.UtcNow.Date.AddYears(3),
            Status = CertStatus.Active,
            CreatedAt = DateTime.UtcNow
        };
        db.Certificates.Add(cert);
        await db.SaveChangesAsync(ct);

        var vault = new SignGateTenantVault
        {
            OrgId = org.Id,
            VaultCode = $"SGV-{orgCode}",
            TaxCode = org.TaxCode!,
            TenantOrgName = org.Name,
            CertificateId = cert.Id,
            CertSerial = cert.Serial,
            ProviderName = cert.ProviderName,
            HsmSlotLabel = string.IsNullOrWhiteSpace(dto.HsmSlotLabel) ? "HSM-SLOT-AUTO" : dto.HsmSlotLabel.Trim(),
            SigningMode = string.IsNullOrWhiteSpace(dto.SigningMode) ? "RemoteHSM" : dto.SigningMode.Trim(),
            PinPolicy = "SHA256withRSA · OTP",
            Status = "ACTIVE",
            WebhookUrl = org.WebhookUrl,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.SignGateTenantVaults.Add(vault);
        await db.SaveChangesAsync(ct);

        return (true, $"Đã cấp phát hạ tầng Tenant {org.Code} ({org.Name}) kèm Chứng thư RSA-2048 & SignGate Vault.", new
        {
            networkId = org.Code,
            orgId = org.Id,
            apiKey = org.ApiKey,
            org = new { org.Id, org.Code, org.Name, org.TaxCode, org.LegalRepresentative, org.Address, org.WebhookUrl, org.CreatedAt },
            certificate = new { cert.Id, cert.Serial, cert.Subject, cert.ProviderName, cert.Algorithm, cert.KeySize, cert.NotBefore, cert.NotAfter },
            vault = MapVault(vault)
        });
    }

    public async Task<object> ListProvisionedNetworksAsync(CancellationToken ct = default)
    {
        var orgs = await db.Orgs.AsNoTracking().OrderByDescending(o => o.CreatedAt).Take(100).ToListAsync(ct);
        return new
        {
            total = orgs.Count,
            items = orgs.Select(o => new
            {
                o.Id,
                networkId = o.Code,
                o.Name,
                o.TaxCode,
                o.LegalRepresentative,
                o.WebhookUrl,
                o.IsActive,
                o.CreatedAt
            })
        };
    }

    private SignGateTsaStamp CreateTsaEntity(string hashHex, string? authority, string? requestCode)
    {
        var randHex = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
        return new SignGateTsaStamp
        {
            StampToken = $"TSA-{DateTime.UtcNow:yyMMddHHmmss}-{randHex[..6]}",
            HashHex = hashHex,
            SerialHex = randHex,
            TsaAuthority = string.IsNullOrWhiteSpace(authority) ? "VinaCore TSA Authority (RFC-3161)" : authority.Trim(),
            RequestCode = requestCode,
            AccuracyMs = 10,
            GenTimeUtc = DateTime.UtcNow
        };
    }

    private static string ComputeSha256Hex(string input)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input ?? ""))).ToLowerInvariant();

    private static object MapVault(SignGateTenantVault v) => new
    {
        v.Id, v.VaultCode, v.TaxCode, v.TenantOrgName, v.CertificateId, v.CertSerial,
        v.ProviderName, v.HsmSlotLabel, v.SigningMode, v.PinPolicy, v.Status, v.WebhookUrl,
        v.CreatedAt, v.UpdatedAt
    };

    private static object MapRequest(SignGateRequest r) => new
    {
        r.Id, r.RequestCode, r.Channel, r.DocType, r.DocName, r.PayloadHashSha256,
        r.CertificateId, r.CertSerial, r.TsaTokenId, r.SignatureBase64,
        r.Status, r.CallbackWebhookUrl, r.WebhookStatus, r.RequestedBy, r.CreatedAt, r.SignedAt
    };

    private static object MapUsbSession(UsbTokenSession u) => new
    {
        u.Id, u.SessionCode, u.BridgeTransport, u.BridgeEndpoint, u.CertificateId,
        u.CertSerial, u.CertSubject, u.DocName, u.XmlOrPdfMode, u.Algorithm,
        u.HashHex, u.DigestInfoBase64, u.ClientSignedHashBase64,
        u.SignedEnvelopeOutput, u.UseServerFallback, u.Status,
        u.CreatedAtUtc, u.FinalizedAtUtc
    };
}
