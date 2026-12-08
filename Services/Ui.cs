using MiniSign.Models;

namespace MiniSign.Services;

public static class Ui
{
    public static (string text, string css) Cert(Certificate c)
    {
        if (c.Status == CertStatus.Revoked) return ("Đã thu hồi", "danger");
        if (c.Status == CertStatus.Suspended) return ("Tạm đình chỉ", "warning");
        if (c.Status == CertStatus.Expired || DateTime.UtcNow.Date > c.NotAfter.Date) return ("Hết hạn", "secondary");
        if (DateTime.UtcNow.Date < c.NotBefore.Date) return ("Chưa hiệu lực", "warning");
        if (c.DaysUntilExpiry <= 7) return ($"Sắp hết hạn ({c.DaysUntilExpiry}n)", "danger");
        if (c.DaysUntilExpiry <= 30) return ($"Cảnh báo ({c.DaysUntilExpiry}n)", "warning");
        return ("Hiệu lực", "success");
    }

    public static (string text, string css) Envelope(EnvelopeStatus s) => s switch
    {
        EnvelopeStatus.Draft => ("Nháp", "secondary"),
        EnvelopeStatus.Pending => ("Đang trình ký", "info"),
        EnvelopeStatus.Completed => ("Hoàn tất ký", "success"),
        EnvelopeStatus.Rejected => ("Từ chối", "danger"),
        EnvelopeStatus.Expired => ("Hết hạn SLA", "warning"),
        EnvelopeStatus.Voided => ("Đã thu hồi", "secondary"),
        _ => (s.ToString(), "secondary")
    };

    public static (string text, string css) Stage(WorkflowStage s) => s switch
    {
        WorkflowStage.Draft => ("Nháp (Draft)", "secondary"),
        WorkflowStage.Sent => ("Đã phát hành (Sent)", "info"),
        WorkflowStage.Signer1Signed => ("Bước 1 đã ký", "primary"),
        WorkflowStage.Signer2Signed => ("Bước 2 đã ký", "primary"),
        WorkflowStage.Completed => ("Hoàn tất", "success"),
        WorkflowStage.Declined => ("Từ chối", "danger"),
        WorkflowStage.Expired => ("Quá hạn (Expired)", "warning"),
        _ => (s.ToString(), "secondary")
    };

    public static (string text, string css) Signer(SignerStatus s) => s switch
    {
        SignerStatus.Waiting => ("Chờ lượt", "secondary"),
        SignerStatus.Pending => ("Chờ ký (OTP)", "warning"),
        SignerStatus.Signed => ("Đã ký", "success"),
        SignerStatus.Rejected => ("Từ chối", "danger"),
        SignerStatus.Skipped => ("Đã bỏ qua", "secondary"),
        _ => (s.ToString(), "secondary")
    };
}
