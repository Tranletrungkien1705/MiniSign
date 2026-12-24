using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace VinaCore.Core.Mesh;

/// <summary>Gửi lại các sự kiện liên ứng dụng còn trong hàng chờ (thiếu khóa, bị từ chối, đích không phản hồi).</summary>
public sealed class VinaMeshRetryService(VinaEventMeshStore store, IHttpClientFactory http, ILoggerFactory logs) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var logger = logs.CreateLogger("VinaCore.Core.Mesh");
        try
        {
            var wait = 30;
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(wait), stoppingToken);
                // Thiếu khóa thì chỉ cảnh báo thưa; hàng chờ trống thì không gọi cơ sở dữ liệu để máy chủ còn được ngủ.
                wait = VinaEventMeshCrypto.IsSigningKeyMissing ? 600 : 30;
                if (!store.MayHavePending) continue;
                try
                {
                    await store.RetryPendingAsync(http.CreateClient(VinaEventMeshHeaders.HttpClientName), logger, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Chưa đọc được hàng chờ sự kiện liên ứng dụng, sẽ thử lại.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
