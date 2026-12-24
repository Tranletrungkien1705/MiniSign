using Microsoft.EntityFrameworkCore;
using MiniSign.Data;
using MiniSign.Models;

namespace MiniSign.Services;

/// <summary>
/// Background worker quét các hồ sơ trình ký đang Pending quá ngưỡng AutoRemindHours
/// mà chưa hoàn tất để ghi nhận nhắc ký tự động cho người ký ở lượt hiện tại.
/// </summary>
public sealed class SignerReminderWorker(
    IServiceScopeFactory scopeFactory,
    IHostEnvironment env,
    ILogger<SignerReminderWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (env.IsEnvironment("Testing"))
            return;

        // Đợi khởi tạo DB/Seed xong trước khi chạy chu kỳ đầu
        await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunSweepOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "SignerReminderWorker sweep skipped.");
            }

            await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken);
        }
    }

    public async Task<int> RunSweepOnceAsync(CancellationToken ct = default)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Hai tiến trình cùng chạy lúc deploy: tiến trình sau đợi rồi mới xét, để không làm trùng.
        await using var one = await VinaCore.Core.Data.VinaSafeMigrator.LockStartupAsync(db.Database.GetConnectionString()!, "minisign-reminder", ct);
        var orderSvc = scope.ServiceProvider.GetRequiredService<ISigningOrderService>();

        var now = DateTime.UtcNow;
        var orgIds = await db.Orgs.IgnoreQueryFilters()
            .Where(o => o.IsActive)
            .Select(o => o.Id)
            .ToListAsync(ct);

        int remindedEnvelopes = 0;
        var tenantCtx = scope.ServiceProvider.GetRequiredService<ITenantContext>();

        foreach (var orgId in orgIds)
        {
            tenantCtx.OrgId = orgId;
            var pendingEnvs = await db.SignEnvelopes
                .Include(e => e.Signers)
                .Where(e => e.Status == EnvelopeStatus.Pending && (e.ExpiresAt == null || e.ExpiresAt > now))
                .ToListAsync(ct);

            foreach (var env in pendingEnvs)
            {
                var cadenceHours = env.AutoRemindHours > 0 ? env.AutoRemindHours : 24;
                var needsRemind = env.Signers.Any(s =>
                    s.Status == SignerStatus.Pending &&
                    !string.Equals(s.Role, "CC", StringComparison.OrdinalIgnoreCase) &&
                    (s.LastRemindedAtUtc ?? s.LastRemindedAt ?? s.ActivatedAt ?? env.SentAt ?? env.CreatedAt).AddHours(cadenceHours) <= now);

                if (!needsRemind) continue;

                var (ok, _, _) = await orderSvc.RemindPendingSignersAsync(env.Id, "AutoSchedule", $"Nhắc tự động sau {cadenceHours}h chưa ký", ct);
                if (ok) remindedEnvelopes++;
            }
        }

        return remindedEnvelopes;
    }
}
