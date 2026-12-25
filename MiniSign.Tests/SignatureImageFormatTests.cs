using System.Reflection;
using PdfSharpCore.Drawing;
using MiniSign.Services;
using Xunit;

namespace MiniSign.Tests;

public class SignatureImageFormatTests
{
    // 24 byte BigTIFF khai 2^62 mục: ImageSharp 2.1.x lặp gần như vô tận (CVE-2026-106116).
    private static readonly byte[] BigTiff =
        [0x49, 0x49, 0x2B, 0, 8, 0, 0, 0, 16, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x40];

    [Fact]
    public async Task AnhChuKy_KhongPhaiPngJpeg_BiBoQuaNgay()
    {
        var ve = typeof(SignedFieldsPdfRenderer).GetMethod("TryDrawImage", BindingFlags.NonPublic | BindingFlags.Static)!;
        var chay = Task.Run(() => (bool)ve.Invoke(null, [null, Convert.ToBase64String(BigTiff), new XRect(0, 0, 100, 50)])!);
        Assert.False(await chay.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
