namespace VinaCore.Core.Consent;

public sealed record VinaConsentPolicy(
    string PolicyVersion = "2026.1",
    string Decree = "Nghị định 13/2023/NĐ-CP",
    string EffectiveDate = "2026-01-01",
    string Title = "Chính sách Bảo vệ & Lưu trữ Dữ liệu Cá nhân VinaCore",
    string Tier1Description = "Tôi đồng ý cho hệ thống lưu trữ và sử dụng thông tin cá nhân (Họ tên, Email, Số điện thoại, Vai trò công việc và thông tin phiên đăng nhập) để khởi tạo tài khoản, xác thực đăng nhập một lần (SSO) và phục vụ vận hành nghiệp vụ theo Nghị định 13/2023/NĐ-CP.",
    string Tier2Description = "Cho phép ghi nhớ tùy chỉnh giao diện (ngôn ngữ, bộ lọc, chế độ hiển thị) và lịch sử hội thoại trợ lý AI Copilot theo tài khoản của tôi.",
    IReadOnlyList<string>? DataCollected = null,
    string RetentionPeriod = "Trong suốt thời gian tài khoản hoạt động và tối đa 12 tháng sau khi yêu cầu xóa/hủy theo quy định kế toán - lưu trữ Việt Nam.",
    IReadOnlyList<string>? UserRights = null)
{
    public static VinaConsentPolicy Default { get; } = new(
        DataCollected:
        [
            "Họ và tên, Email, Số điện thoại công việc",
            "Vai trò công việc (Role), Đơn vị / Đại lý trực thuộc",
            "Nhật ký phiên đăng nhập (Thời điểm UTC, Địa chỉ IP, User-Agent)",
            "Tùy chọn giao diện & lịch sử hội thoại Copilot (chỉ lưu khi bật Mức 2)"
        ],
        UserRights:
        [
            "Quyền được biết và xem lại lịch sử đồng thuận",
            "Quyền tải xuống bản sao dữ liệu cá nhân (JSON)",
            "Quyền rút lại đồng thuận Mức 2 (tùy chọn) hoặc toàn bộ bất cứ lúc nào",
            "Quyền khiếu nại và yêu cầu chỉnh sửa/xóa dữ liệu theo NĐ 13/2023/NĐ-CP"
        ]);
}

public sealed record UserConsentRecord(
    string Id,
    string UserId,
    string Email,
    string FullName,
    string? Phone,
    string? Role,
    string SystemCode,
    bool ConsentProfileAndLogin,
    bool ConsentPreferencesAndAiHistory,
    string PolicyVersion,
    DateTimeOffset AcceptedAtUtc,
    string? IpAddress,
    string? UserAgent,
    DateTimeOffset? RevokedAtUtc,
    string? OrgId = null);

public sealed record AcceptConsentRequest(
    string? UserId,
    string Email,
    string FullName,
    string? Phone = null,
    string? Role = null,
    string? SystemCode = null,
    bool ConsentProfileAndLogin = false,
    bool ConsentPreferencesAndAiHistory = false,
    string? PolicyVersion = null);

public sealed record RevokeConsentRequest(
    string? UserId = null,
    string? Email = null,
    bool RevokeTier2Only = false);

public sealed record ConsentStatusResponse(
    bool HasAcceptedTier1,
    bool HasAcceptedTier2,
    bool IsRevoked,
    string PolicyVersion,
    UserConsentRecord? LatestRecord);

public sealed record ConsentExportPackage(
    string PolicyVersion,
    DateTimeOffset ExportedAtUtc,
    string? UserId,
    string? Email,
    ConsentStatusResponse CurrentStatus,
    IReadOnlyList<UserConsentRecord> History);

public sealed record ConsentValidationResult(
    bool IsValid,
    string? ErrorCode = null,
    string? Message = null);

public sealed class VinaConsentRequiredException : InvalidOperationException
{
    public VinaConsentRequiredException(string message) : base(message) { }
}

public static class VinaConsentValidator
{
    public const string RequiredErrorMessage =
        "Bạn cần xác nhận đồng ý lưu trữ thông tin cá nhân bắt buộc (Mức 1 theo NĐ 13/2023/NĐ-CP) trước khi đăng ký hoặc tiếp tục.";

    public static ConsentValidationResult ValidateRegistration(
        bool consentProfileAndLogin,
        string? email = null,
        string? fullName = null)
    {
        if (!consentProfileAndLogin)
        {
            return new ConsentValidationResult(false, "CONSENT_TIER1_REQUIRED", RequiredErrorMessage);
        }

        if (email is not null && string.IsNullOrWhiteSpace(email))
        {
            return new ConsentValidationResult(false, "EMAIL_REQUIRED", "Email không được để trống.");
        }

        if (fullName is not null && string.IsNullOrWhiteSpace(fullName))
        {
            return new ConsentValidationResult(false, "FULLNAME_REQUIRED", "Họ và tên không được để trống.");
        }

        return new ConsentValidationResult(true);
    }

    public static ConsentValidationResult ValidateRequest(AcceptConsentRequest request)
    {
        if (request is null)
        {
            return new ConsentValidationResult(false, "INVALID_REQUEST", "Dữ liệu xác nhận đồng thuận không hợp lệ.");
        }

        if (!request.ConsentProfileAndLogin)
        {
            return new ConsentValidationResult(false, "CONSENT_TIER1_REQUIRED", RequiredErrorMessage);
        }

        if (string.IsNullOrWhiteSpace(request.Email))
        {
            return new ConsentValidationResult(false, "EMAIL_REQUIRED", "Vui lòng cung cấp Email.");
        }

        var trimmedEmail = request.Email.Trim();
        var atIdx = trimmedEmail.IndexOf('@');
        if (trimmedEmail.Length > 256 ||
            atIdx <= 0 ||
            atIdx >= trimmedEmail.Length - 2 ||
            trimmedEmail.IndexOf('.', atIdx) <= atIdx + 1 ||
            trimmedEmail.IndexOfAny(['<', '>', '"', '\'', ';', ' ', '\r', '\n']) >= 0)
        {
            return new ConsentValidationResult(false, "INVALID_EMAIL", "Địa chỉ Email không hợp lệ.");
        }

        if (string.IsNullOrWhiteSpace(request.FullName) || request.FullName.Trim().Length > 200)
        {
            return new ConsentValidationResult(false, "FULLNAME_REQUIRED", "Vui lòng cung cấp Họ và tên hợp lệ.");
        }

        return new ConsentValidationResult(true);
    }
}
