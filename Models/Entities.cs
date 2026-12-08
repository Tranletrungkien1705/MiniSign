namespace MiniSign.Models;

public interface IOrgOwned { Guid OrgId { get; set; } }

public enum CertStatus { Active = 0, Revoked = 1, Expired = 2, Suspended = 3 }
public enum EnvelopeStatus { Draft = 0, Pending = 1, Completed = 2, Rejected = 3, Expired = 4, Voided = 5 }
public enum WorkflowStage { Draft = 0, Sent = 1, Signer1Signed = 2, Signer2Signed = 3, Completed = 4, Declined = 5, Expired = 6 }
public enum SignerStatus { Waiting = 0, Pending = 1, Signed = 2, Rejected = 3, Skipped = 4 }

public record PagedResult<T>(List<T> Items, int TotalCount, int Page, int PageSize, int TotalPages);

public class Org
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = "ORG-DEFAULT";
    public string Name { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public string? TaxCode { get; set; }
    public string? LegalRepresentative { get; set; }
    public string? Address { get; set; }
    public string? WebhookUrl { get; set; }
    public string OtpChannel { get; set; } = "Email";
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

// Chứng thư số (RSA keypair) — mô phỏng CKS dùng ký hóa đơn/tài liệu
public class Certificate : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public string Subject { get; set; } = "";           // CN — chủ thể (VD "Công ty ABC")
    public string Serial { get; set; } = "";            // Số serial (GLOBAL unique — verify công khai)
    public string ProviderName { get; set; } = "Internal PKI";
    public string? TaxCode { get; set; }
    public int KeySize { get; set; } = 2048;
    public string? ThumbprintSha256 { get; set; }
    public string PublicKeyPem { get; set; } = "";
    public string PrivateKeyPem { get; set; } = "";     // (lab: lưu thẳng; thực tế nằm trong HSM/USB token)
    public string Algorithm { get; set; } = "SHA256withRSA";
    public DateTime NotBefore { get; set; } = DateTime.Today;
    public DateTime NotAfter { get; set; } = DateTime.Today.AddYears(3);
    public CertStatus Status { get; set; } = CertStatus.Active;
    public DateTime? RevokedAt { get; set; }
    public string? RevocationReasonCode { get; set; }
    public string? RevocationNote { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public bool IsUsable => Status == CertStatus.Active && DateTime.UtcNow.Date >= NotBefore.Date && DateTime.UtcNow.Date <= NotAfter.Date;
    public int DaysUntilExpiry => (int)Math.Ceiling((NotAfter.Date - DateTime.UtcNow.Date).TotalDays);
}

// Nhật ký một lần ký
public class SignLog : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public int CertificateId { get; set; }
    public Certificate? Certificate { get; set; }
    public int? EnvelopeId { get; set; }
    public string? EnvelopeCode { get; set; }
    public string? SignerName { get; set; }
    public string DocName { get; set; } = "";
    public string Hash { get; set; } = "";              // SHA256 hex của nội dung
    public string Signature { get; set; } = "";         // base64
    public int ContentLength { get; set; }
    public string ActionType { get; set; } = "Sign";    // Sign / EnvelopeStep / BulkSign
    public string AuthMethod { get; set; } = "RSA-2048";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

// Hồ sơ trình ký đa bước (Multi-Signer Envelope)
public class SignEnvelope : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public string Code { get; set; } = "";
    public string DocName { get; set; } = "";
    public string Category { get; set; } = "Hợp đồng";
    public string RoutingMode { get; set; } = "Sequential";
    public string Content { get; set; } = "";
    public string ContentHash { get; set; } = "";
    public EnvelopeStatus Status { get; set; } = EnvelopeStatus.Pending;
    public WorkflowStage WorkflowStage { get; set; } = WorkflowStage.Sent;
    public int SlaHours { get; set; } = 72;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SentAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? DeclinedAt { get; set; }
    public string? DeclineReason { get; set; }
    public List<EnvelopeSigner> Signers { get; set; } = new();
}

// Người ký theo thứ tự định tuyến trong hồ sơ trình ký
public class EnvelopeSigner : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public int EnvelopeId { get; set; }
    public SignEnvelope? Envelope { get; set; }
    public int StepOrder { get; set; }
    public string SignerName { get; set; } = "";
    public string SignerEmail { get; set; } = "";
    public string RoleName { get; set; } = "Signer";    // Signer / Approver / Seal
    public string AuthMethod { get; set; } = "EmailOTP";
    public int CertificateId { get; set; }
    public Certificate? Certificate { get; set; }
    public string OtpCode { get; set; } = "";
    public DateTime? OtpExpiresAt { get; set; }
    public SignerStatus Status { get; set; } = SignerStatus.Waiting;
    public string? Signature { get; set; }
    public DateTime? ActivatedAt { get; set; }
    public DateTime? SignedAt { get; set; }
    public DateTime? LastRemindedAt { get; set; }
    public int ReminderCount { get; set; }
    public string? RejectReason { get; set; }
}

// Danh bạ Người ký & Đối tác (Master Data)
public class SignerContact : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public string ContactCode { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string? PhoneNumber { get; set; }
    public string? CompanyName { get; set; }
    public string? TaxCode { get; set; }
    public string? JobTitle { get; set; }
    public string ContactGroup { get; set; } = "Nội bộ"; // Nội bộ / Khách hàng / Đại lý / Nhà cung cấp
    public string DefaultAuthMethod { get; set; } = "EmailOTP";
    public int? DefaultCertificateId { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

// Nhật ký kiểm tra cổng xác thực công khai
public class VerifyAuditLog : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public string QueryInput { get; set; } = "";
    public string Method { get; set; } = "Hash";        // Hash / EnvelopeCode / CertSerial / RsaSignature
    public string ResultCode { get; set; } = "VALID";   // VALID / REVOKED / EXPIRED / TAMPERED / NOT_FOUND
    public string? CertSerial { get; set; }
    public string? EnvelopeCode { get; set; }
    public string? Summary { get; set; }
    public DateTime VerifiedAt { get; set; } = DateTime.UtcNow;
}
