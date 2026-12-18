using Microsoft.EntityFrameworkCore;
using MiniSign.Models;

namespace MiniSign.Data;

public sealed class WebhookDlqDbContext : DbContext
{
    private readonly bool _isPostgres;

    public WebhookDlqDbContext(DbContextOptions<WebhookDlqDbContext> options, bool isPostgres) : base(options)
    {
        _isPostgres = isPostgres;
    }

    public DbSet<WebhookDeliveryEntity> Deliveries => Set<WebhookDeliveryEntity>();
    public DbSet<WebhookEndpointEntity> Endpoints => Set<WebhookEndpointEntity>();

    public static WebhookDlqDbContext Create(string connStr, bool isPostgres)
    {
        var builder = new DbContextOptionsBuilder<WebhookDlqDbContext>();
        if (isPostgres)
            builder.UseNpgsql(connStr);
        else
            builder.UseSqlite(connStr);

        return new WebhookDlqDbContext(builder.Options, isPostgres);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        string Col(string pascal) => _isPostgres ? pascal.ToLowerInvariant() : pascal;

        b.Entity<WebhookDeliveryEntity>(e =>
        {
            e.ToTable(_isPostgres ? "vinawebhookdeliveries" : "VinaWebhookDeliveries");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName(Col(nameof(WebhookDeliveryEntity.Id)));
            e.Property(x => x.AppCode).HasColumnName(Col(nameof(WebhookDeliveryEntity.AppCode)));
            e.Property(x => x.DeliveryCode).HasColumnName(Col(nameof(WebhookDeliveryEntity.DeliveryCode)));
            e.Property(x => x.EventType).HasColumnName(Col(nameof(WebhookDeliveryEntity.EventType)));
            e.Property(x => x.TargetUrl).HasColumnName(Col(nameof(WebhookDeliveryEntity.TargetUrl)));
            e.Property(x => x.Status).HasColumnName(Col(nameof(WebhookDeliveryEntity.Status)));
            e.Property(x => x.HttpStatusCode).HasColumnName(Col(nameof(WebhookDeliveryEntity.HttpStatusCode)));
            e.Property(x => x.LatencyMs).HasColumnName(Col(nameof(WebhookDeliveryEntity.LatencyMs)));
            e.Property(x => x.RetryCount).HasColumnName(Col(nameof(WebhookDeliveryEntity.RetryCount)));
            e.Property(x => x.MaxRetries).HasColumnName(Col(nameof(WebhookDeliveryEntity.MaxRetries)));
            e.Property(x => x.SigningSecretHint).HasColumnName(Col(nameof(WebhookDeliveryEntity.SigningSecretHint)));
            e.Property(x => x.SignatureHeader).HasColumnName(Col(nameof(WebhookDeliveryEntity.SignatureHeader)));
            e.Property(x => x.RequestPayloadJson).HasColumnName(Col(nameof(WebhookDeliveryEntity.RequestPayloadJson)));
            e.Property(x => x.ResponsePayloadJson).HasColumnName(Col(nameof(WebhookDeliveryEntity.ResponsePayloadJson)));
            e.Property(x => x.AttemptHistoryJson).HasColumnName(Col(nameof(WebhookDeliveryEntity.AttemptHistoryJson)));
            e.Property(x => x.LastError).HasColumnName(Col(nameof(WebhookDeliveryEntity.LastError)));
            e.Property(x => x.CreatedAtUtc).HasColumnName(Col(nameof(WebhookDeliveryEntity.CreatedAtUtc)));
            e.Property(x => x.LastAttemptAtUtc).HasColumnName(Col(nameof(WebhookDeliveryEntity.LastAttemptAtUtc)));
            e.Property(x => x.ReplayedAtUtc).HasColumnName(Col(nameof(WebhookDeliveryEntity.ReplayedAtUtc)));
            e.Property(x => x.EndpointId).HasColumnName(Col(nameof(WebhookDeliveryEntity.EndpointId)));
        });

        b.Entity<WebhookEndpointEntity>(e =>
        {
            e.ToTable(_isPostgres ? "vinawebhookendpoints" : "VinaWebhookEndpoints");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName(Col(nameof(WebhookEndpointEntity.Id)));
            e.Property(x => x.AppCode).HasColumnName(Col(nameof(WebhookEndpointEntity.AppCode)));
            e.Property(x => x.Name).HasColumnName(Col(nameof(WebhookEndpointEntity.Name)));
            e.Property(x => x.TargetUrl).HasColumnName(Col(nameof(WebhookEndpointEntity.TargetUrl)));
            e.Property(x => x.SecretHint).HasColumnName(Col(nameof(WebhookEndpointEntity.SecretHint)));
            e.Property(x => x.SigningSecret).HasColumnName(Col(nameof(WebhookEndpointEntity.SigningSecret)));
            e.Property(x => x.SubscribedEventsJson).HasColumnName(Col(nameof(WebhookEndpointEntity.SubscribedEventsJson)));
            e.Property(x => x.IsActive).HasColumnName(Col(nameof(WebhookEndpointEntity.IsActive)));
            e.Property(x => x.LastPingStatusCode).HasColumnName(Col(nameof(WebhookEndpointEntity.LastPingStatusCode)));
            e.Property(x => x.LastPingLatencyMs).HasColumnName(Col(nameof(WebhookEndpointEntity.LastPingLatencyMs)));
            e.Property(x => x.LastPingOk).HasColumnName(Col(nameof(WebhookEndpointEntity.LastPingOk)));
            e.Property(x => x.LastPingMessage).HasColumnName(Col(nameof(WebhookEndpointEntity.LastPingMessage)));
            e.Property(x => x.LastPingAtUtc).HasColumnName(Col(nameof(WebhookEndpointEntity.LastPingAtUtc)));
            e.Property(x => x.CreatedAtUtc).HasColumnName(Col(nameof(WebhookEndpointEntity.CreatedAtUtc)));
            e.Property(x => x.UpdatedAtUtc).HasColumnName(Col(nameof(WebhookEndpointEntity.UpdatedAtUtc)));
        });
    }
}
