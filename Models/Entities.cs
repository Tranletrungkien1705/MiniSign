namespace MiniSign.Models;

public interface IOrgOwned { Guid OrgId { get; set; } }

/// <summary>Đường dẫn ảnh, video, PDF gắn vào một chứng thư hoặc hồ sơ đã xác thực.</summary>
public class SignMediaBundle : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public string Scope { get; set; } = "";
    public string Images { get; set; } = "";
    public string Videos { get; set; } = "";
    public string Pdfs { get; set; } = "";
}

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
    public DateTime NotBefore { get; set; } = DateTime.UtcNow.Date;
    public DateTime NotAfter { get; set; } = DateTime.UtcNow.Date.AddYears(3);
    public CertStatus Status { get; set; } = CertStatus.Active;
    public DateTime? RevokedAt { get; set; }
    public string? RevocationReasonCode { get; set; }
    public string? RevocationNote { get; set; }
    public string? SealImageUrl { get; set; }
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
    public int AutoRemindHours { get; set; } = 24;
    public int? TemplateId { get; set; }
    public int? BulkSendBatchId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SentAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? DeclinedAt { get; set; }
    public string? DeclineReason { get; set; }
    public List<EnvelopeSigner> Signers { get; set; } = new();
    public List<EnvelopeField> Fields { get; set; } = new();
}

// Người ký theo thứ tự định tuyến trong hồ sơ trình ký
public class EnvelopeSigner : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public int EnvelopeId { get; set; }
    public SignEnvelope? Envelope { get; set; }
    public int StepOrder { get; set; }
    public int RoutingOrder { get; set; } = 1;
    public string SignerName { get; set; } = "";
    public string SignerEmail { get; set; } = "";
    public string Role { get; set; } = "Signer";        // Signer | Approver | CC
    public string RoleName { get; set; } = "Signer";    // Nhãn hiển thị (VD: Giám đốc, Pháp chế, CC)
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
    public DateTime? LastRemindedAtUtc { get; set; }
    public int ReminderCount { get; set; }
    public string? RejectReason { get; set; }
}

// Tọa độ ô ký trực quan gắn theo từng hồ sơ (Signature | Initial | Date | Text | TaxStamp)
public class EnvelopeField : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public int EnvelopeId { get; set; }
    public SignEnvelope? Envelope { get; set; }
    public int PageNumber { get; set; } = 1;
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 176;
    public double Height { get; set; } = 68;
    public string FieldType { get; set; } = "Signature"; // Signature | Initial | Date | Text | TaxStamp
    public string? RecipientId { get; set; }
    public string? SignerName { get; set; }
    public string? SignerRole { get; set; }
    public string Label { get; set; } = "Chữ ký số";
    public bool Required { get; set; } = true;
    public string? TextValue { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

// Mẫu hợp đồng trình ký chuẩn hóa (dùng tạo nhanh & gửi hàng loạt từ CSV)
public class SigningTemplate : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "Hợp đồng";
    public string DocNamePattern { get; set; } = "HopDong_{{HoTen}}.pdf";
    public string ContentTemplate { get; set; } = "";
    public string DefaultRoutingMode { get; set; } = "Sequential";
    public int SlaHours { get; set; } = 72;
    public string RolesJson { get; set; } = "[]";
    public string FieldsJson { get; set; } = "[]";
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

// Lô gửi hồ sơ hàng loạt từ mẫu & CSV
public class BulkSendBatch : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public string BatchCode { get; set; } = "";
    public int TemplateId { get; set; }
    public string TemplateName { get; set; } = "";
    public string RoutingMode { get; set; } = "Sequential";
    public int TotalCount { get; set; }
    public int SuccessCount { get; set; }
    public int FailedCount { get; set; }
    public string CreatedBy { get; set; } = "Operator";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public List<BulkSendEnvelope> Items { get; set; } = new();
}

// Theo dõi từng hồ sơ được phát hành qua gửi hàng loạt CSV
public class BulkSendEnvelope : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public int BatchId { get; set; }
    public BulkSendBatch? Batch { get; set; }
    public int TemplateId { get; set; }
    public int? EnvelopeId { get; set; }
    public string EnvelopeCode { get; set; } = "";
    public string DocName { get; set; } = "";
    public string RecipientName { get; set; } = "";
    public string RecipientEmail { get; set; } = "";
    public int RowIndex { get; set; }
    public string Status { get; set; } = "Sent"; // Sent | Failed
    public string? ErrorMessage { get; set; }
    public DateTime DispatchedAtUtc { get; set; } = DateTime.UtcNow;
}

// Nhật ký gửi nhắc người ký chưa hoàn tất
public class SignerReminderLog : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public int EnvelopeId { get; set; }
    public string EnvelopeCode { get; set; } = "";
    public int SignerId { get; set; }
    public string SignerName { get; set; } = "";
    public string SignerEmail { get; set; } = "";
    public int RoutingOrder { get; set; } = 1;
    public string Channel { get; set; } = "Email";
    public string Message { get; set; } = "";
    public DateTime SentAtUtc { get; set; } = DateTime.UtcNow;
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

public class SignGateTenantVault : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public string VaultCode { get; set; } = "";
    public string TaxCode { get; set; } = "";
    public string TenantOrgName { get; set; } = "";
    public int? CertificateId { get; set; }
    public Certificate? Certificate { get; set; }
    public string CertSerial { get; set; } = "";
    public string ProviderName { get; set; } = "VinaCA HSM";
    public string HsmSlotLabel { get; set; } = "SLOT-01";
    public string SigningMode { get; set; } = "RemoteHSM"; // RemoteHSM / UsbToken / CloudRSSP
    public string PinPolicy { get; set; } = "SHA256withRSA";
    public string Status { get; set; } = "ACTIVE";          // ACTIVE / SUSPENDED / EXPIRED
    public string? WebhookUrl { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class SignGateRequest : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public string RequestCode { get; set; } = "";
    public string Channel { get; set; } = "TVAN";          // TVAN / QCONTRACT / QINVOICE / DMS
    public string DocType { get; set; } = "XML_TT78";      // XML_TT78 / PDF_PADES / HASH_RSSP
    public string DocName { get; set; } = "";
    public string SourceContent { get; set; } = "";
    public string PayloadHashSha256 { get; set; } = "";
    public int? CertificateId { get; set; }
    public Certificate? Certificate { get; set; }
    public string CertSerial { get; set; } = "";
    public string? TsaTokenId { get; set; }
    public string? SignatureBase64 { get; set; }
    public string Status { get; set; } = "QUEUED";         // QUEUED / SIGNED / VERIFIED / FAILED
    public string? CallbackWebhookUrl { get; set; }
    public string WebhookStatus { get; set; } = "NONE";    // NONE / DELIVERED / PENDING / FAILED
    public string RequestedBy { get; set; } = "SignGate API";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SignedAt { get; set; }
}

public class SignGateTsaStamp : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public string StampToken { get; set; } = "";
    public string PolicyOid { get; set; } = "1.2.840.113549.1.9.16.2.14";
    public string DigestAlgorithm { get; set; } = "SHA-256";
    public string HashHex { get; set; } = "";
    public string SerialHex { get; set; } = "";
    public string TsaAuthority { get; set; } = "VinaCore TSA Authority (RFC-3161)";
    public string? RequestCode { get; set; }
    public int AccuracyMs { get; set; } = 12;
    public DateTime GenTimeUtc { get; set; } = DateTime.UtcNow;
}

public class SignGateCrlOcspCheck : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public string CertSerial { get; set; } = "";
    public string CheckType { get; set; } = "OCSP";        // OCSP / CRL
    public string RevocationStatus { get; set; } = "GOOD"; // GOOD / REVOKED / EXPIRED / UNKNOWN
    public string ResponderUrl { get; set; } = "http://ocsp.vinaca.vn/status";
    public string? ReasonCode { get; set; }
    public string? Summary { get; set; }
    public DateTime CheckedAtUtc { get; set; } = DateTime.UtcNow;
}

public class SignGateWebhookEvent : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public string EventCode { get; set; } = "";
    public string? RequestCode { get; set; }
    public string TargetUrl { get; set; } = "";
    public string EventType { get; set; } = "signgate.signed";
    public string PayloadJson { get; set; } = "{}";
    public int HttpStatus { get; set; } = 200;
    public int AttemptCount { get; set; } = 1;
    public string Status { get; set; } = "DELIVERED";      // DELIVERED / PENDING / FAILED
    public string? LastError { get; set; }
    public DateTime LastDispatchedAtUtc { get; set; } = DateTime.UtcNow;
}

public class UsbTokenSession : IOrgOwned
{
    public int Id { get; set; }
    public Guid OrgId { get; set; }
    public string SessionCode { get; set; } = "";
    public string BridgeTransport { get; set; } = "HTTP";  // HTTP / WS / SERVER_FALLBACK
    public string BridgeEndpoint { get; set; } = "http://localhost:19898/api/Signature";
    public int CertificateId { get; set; }
    public string CertSerial { get; set; } = "";
    public string CertSubject { get; set; } = "";
    public string DocName { get; set; } = "";
    public string XmlOrPdfMode { get; set; } = "XML";      // XML / PDF / HASH
    public string Algorithm { get; set; } = "SHA256withRSA";
    public string SourceContent { get; set; } = "";
    public string HashHex { get; set; } = "";
    public string DigestInfoBase64 { get; set; } = "";
    public string? ClientSignedHashBase64 { get; set; }
    public string? SignedEnvelopeOutput { get; set; }
    public bool UseServerFallback { get; set; }
    public string Status { get; set; } = "HASH_PREPARED";  // HASH_PREPARED / FINALIZED / SERVER_FALLBACK / FAILED
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? FinalizedAtUtc { get; set; }
}

public class WebhookEndpointEntity
{
    public string Id { get; set; } = "";
    public string AppCode { get; set; } = "MiniSign";
    public string Name { get; set; } = "";
    public string TargetUrl { get; set; } = "";
    public string SecretHint { get; set; } = "";
    public string SigningSecret { get; set; } = "";
    public string SubscribedEventsJson { get; set; } = "[]";
    public int IsActive { get; set; } = 1;
    public int? LastPingStatusCode { get; set; }
    public int? LastPingLatencyMs { get; set; }
    public int? LastPingOk { get; set; }
    public string? LastPingMessage { get; set; }
    public string? LastPingAtUtc { get; set; }
    public string CreatedAtUtc { get; set; } = "";
    public string UpdatedAtUtc { get; set; } = "";
}

public class WebhookDeliveryEntity
{
    public string Id { get; set; } = "";
    public string AppCode { get; set; } = "MiniSign";
    public string DeliveryCode { get; set; } = "";
    public string EventType { get; set; } = "";
    public string TargetUrl { get; set; } = "";
    public string Status { get; set; } = "";
    public int HttpStatusCode { get; set; }
    public int LatencyMs { get; set; }
    public int RetryCount { get; set; }
    public int MaxRetries { get; set; }
    public string SigningSecretHint { get; set; } = "";
    public string SignatureHeader { get; set; } = "";
    public string RequestPayloadJson { get; set; } = "";
    public string ResponsePayloadJson { get; set; } = "";
    public string AttemptHistoryJson { get; set; } = "[]";
    public string LastError { get; set; } = "";
    public string CreatedAtUtc { get; set; } = "";
    public string LastAttemptAtUtc { get; set; } = "";
    public string? ReplayedAtUtc { get; set; }
    public string? EndpointId { get; set; }
}
