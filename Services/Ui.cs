using MiniSign.Models;
namespace MiniSign.Services;

public static class Ui
{
    public static (string text, string css) Cert(Certificate c)
    {
        if (c.Status == CertStatus.Revoked) return ("Đã thu hồi", "danger");
        if (DateTime.Today > c.NotAfter) return ("Hết hạn", "secondary");
        if (DateTime.Today < c.NotBefore) return ("Chưa hiệu lực", "warning");
        return ("Hiệu lực", "success");
    }

    public static (string text, string css) Envelope(EnvelopeStatus s) => s switch
    {
        EnvelopeStatus.Draft => ("Nháp", "secondary"),
        EnvelopeStatus.Pending => ("Đang trình ký", "info"),
        EnvelopeStatus.Completed => ("Hoàn tất ký", "success"),
        EnvelopeStatus.Rejected => ("Từ chối", "danger"),
        _ => (s.ToString(), "secondary")
    };

    public static (string text, string css) Signer(SignerStatus s) => s switch
    {
        SignerStatus.Waiting => ("Chờ lượt", "secondary"),
        SignerStatus.Pending => ("Chờ ký (OTP)", "warning"),
        SignerStatus.Signed => ("Đã ký", "success"),
        SignerStatus.Rejected => ("Từ chối", "danger"),
        _ => (s.ToString(), "secondary")
    };
}
