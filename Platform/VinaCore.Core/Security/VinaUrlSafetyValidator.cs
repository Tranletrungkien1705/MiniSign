using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace VinaCore.Core.Security;

/// <summary>
/// Shared SSRF protection helper validating external HTTP/HTTPS URLs and hosts against loopback,
/// link-local, metadata, and private IPv4/IPv6 network ranges.
/// </summary>
public static class VinaUrlSafetyValidator
{
    public static bool IsValidHttpOrHttpsUri(string? rawUrl, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(rawUrl)) return false;
        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var parsed)) return false;
        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        uri = parsed;
        return true;
    }

    public static async Task<(bool IsSafe, string? Reason)> ValidatePublicHttpUrlAsync(
        string? rawUrl,
        ILogger? logger = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return (false, "URL không được để trống.");
        }

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return (false, "Định dạng URL không hợp lệ.");
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return (false, "Chỉ cho phép giao thức HTTP hoặc HTTPS.");
        }

        var host = string.IsNullOrWhiteSpace(uri.DnsSafeHost) ? uri.Host : uri.DnsSafeHost;
        return await ValidatePublicHostAsync(host, logger, ct);
    }

    public static async Task<(bool IsSafe, string? Reason)> ValidatePublicHostAsync(
        string? rawHost,
        ILogger? logger = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawHost))
        {
            return (false, "Host không được để trống.");
        }

        var host = rawHost.Trim().Trim('[', ']').ToLowerInvariant();
        if (string.IsNullOrEmpty(host) ||
            host == "localhost" ||
            host.EndsWith(".localhost") ||
            host.EndsWith(".local") ||
            host.EndsWith(".internal") ||
            host == "metadata.google.internal")
        {
            return (false, $"Từ chối host nội bộ hoặc metadata: {host}");
        }

        if (IPAddress.TryParse(host, out var directIp))
        {
            return IsPrivateOrReservedIp(directIp)
                ? (false, $"Từ chối địa chỉ IP nội bộ/đặc biệt: {directIp}")
                : (true, null);
        }

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, ct);
            if (addresses.Length == 0)
            {
                return (false, $"Không phân giải được DNS cho host: {host}");
            }

            foreach (var addr in addresses)
            {
                if (IsPrivateOrReservedIp(addr))
                {
                    return (false, $"Host {host} phân giải tới IP nội bộ không hợp lệ ({addr}).");
                }
            }

            return (true, null);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Không thể phân giải DNS cho host kiểm tra an toàn: {Host}", host);
            return (false, $"Lỗi phân giải DNS cho host {host}: {ex.Message}");
        }
    }

    public static bool IsPrivateOrReservedIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = ip.GetAddressBytes();
            if (bytes[0] == 0) return true;
            if (bytes[0] == 10) return true;
            if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) return true;
            if (bytes[0] == 127) return true;
            if (bytes[0] == 169 && bytes[1] == 254) return true;
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;
            if (bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 0) return true;
            if (bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 2) return true;
            if (bytes[0] == 192 && bytes[1] == 168) return true;
            if (bytes[0] == 198 && (bytes[1] == 18 || bytes[1] == 19)) return true;
            if (bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100) return true;
            if (bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113) return true;
            if (bytes[0] >= 224) return true;
            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.IPv6Loopback)) return true;
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.IsIPv6Teredo) return true;

            var bytes = ip.GetAddressBytes();
            if ((bytes[0] & 0xFE) == 0xFC) return true;
            if (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80) return true;

            var isIpv4Compatible = true;
            for (var i = 0; i < 12; i++)
            {
                if (bytes[i] != 0)
                {
                    isIpv4Compatible = false;
                    break;
                }
            }
            if (isIpv4Compatible) return true;

            if (bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xFF && bytes[3] == 0x9B) return true;
            if (bytes[0] == 0x20 && bytes[1] == 0x02) return true;
            if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x00 && bytes[3] == 0x00) return true;
            if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0D && bytes[3] == 0xB8) return true;
            if ((bytes[0] & 0xE0) != 0x20) return true;

            return false;
        }

        return true;
    }
}
