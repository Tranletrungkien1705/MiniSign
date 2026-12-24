using Microsoft.EntityFrameworkCore;
using MiniSign.Models;

namespace MiniSign.Data;

public class AppDbContext : DbContext
{
    private readonly Guid _orgId;
    private readonly ITenantContext _tenant;
    public AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext tenant) : base(options) => (_orgId, _tenant) = (tenant.OrgId, tenant);

    public DbSet<Org> Orgs => Set<Org>();
    public DbSet<Certificate> Certificates => Set<Certificate>();
    public DbSet<SignMediaBundle> SignMediaBundles => Set<SignMediaBundle>();
    public DbSet<SignLog> SignLogs => Set<SignLog>();
    public DbSet<SignEnvelope> SignEnvelopes => Set<SignEnvelope>();
    public DbSet<EnvelopeSigner> EnvelopeSigners => Set<EnvelopeSigner>();
    public DbSet<EnvelopeField> EnvelopeFields => Set<EnvelopeField>();
    public DbSet<SigningTemplate> SigningTemplates => Set<SigningTemplate>();
    public DbSet<BulkSendBatch> BulkSendBatches => Set<BulkSendBatch>();
    public DbSet<BulkSendEnvelope> BulkSendEnvelopes => Set<BulkSendEnvelope>();
    public DbSet<SignerReminderLog> SignerReminderLogs => Set<SignerReminderLog>();
    public DbSet<SignerContact> SignerContacts => Set<SignerContact>();
    public DbSet<VerifyAuditLog> VerifyAuditLogs => Set<VerifyAuditLog>();
    public DbSet<SignGateTenantVault> SignGateTenantVaults => Set<SignGateTenantVault>();
    public DbSet<SignGateRequest> SignGateRequests => Set<SignGateRequest>();
    public DbSet<SignGateTsaStamp> SignGateTsaStamps => Set<SignGateTsaStamp>();
    public DbSet<SignGateCrlOcspCheck> SignGateCrlOcspChecks => Set<SignGateCrlOcspCheck>();
    public DbSet<SignGateWebhookEvent> SignGateWebhookEvents => Set<SignGateWebhookEvent>();
    public DbSet<UsbTokenSession> UsbTokenSessions => Set<UsbTokenSession>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        if (Database.IsNpgsql()) b.HasDefaultSchema("minisign");
        b.Entity<Org>().HasIndex(x => x.ApiKey).IsUnique();
        b.Entity<SignMediaBundle>(e => { e.HasIndex(x => new { x.OrgId, x.Scope }).IsUnique(); e.HasQueryFilter(x => x.OrgId == _orgId); });
        b.Entity<Certificate>(e =>
        {
            e.HasIndex(x => x.Serial).IsUnique();           // verify công khai xuyên tenant theo serial
            e.Ignore(x => x.IsUsable);
            e.Ignore(x => x.DaysUntilExpiry);
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
        b.Entity<SignLog>(e =>
        {
            e.HasIndex(x => new { x.OrgId, x.CertificateId });
            e.HasOne(x => x.Certificate).WithMany().HasForeignKey(x => x.CertificateId);
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
        b.Entity<SignEnvelope>(e =>
        {
            e.HasIndex(x => new { x.OrgId, x.Code }).IsUnique();
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
        b.Entity<EnvelopeSigner>(e =>
        {
            e.HasIndex(x => new { x.EnvelopeId, x.StepOrder });
            e.HasOne(x => x.Envelope).WithMany(x => x.Signers).HasForeignKey(x => x.EnvelopeId);
            e.HasOne(x => x.Certificate).WithMany().HasForeignKey(x => x.CertificateId);
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
        b.Entity<EnvelopeField>(e =>
        {
            e.HasIndex(x => new { x.EnvelopeId, x.PageNumber });
            e.HasOne(x => x.Envelope).WithMany(x => x.Fields).HasForeignKey(x => x.EnvelopeId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
        b.Entity<SigningTemplate>(e =>
        {
            e.HasIndex(x => new { x.OrgId, x.Code }).IsUnique();
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
        b.Entity<BulkSendBatch>(e =>
        {
            e.HasIndex(x => new { x.OrgId, x.BatchCode }).IsUnique();
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
        b.Entity<BulkSendEnvelope>(e =>
        {
            e.HasIndex(x => new { x.BatchId, x.RowIndex });
            e.HasOne(x => x.Batch).WithMany(x => x.Items).HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
        b.Entity<SignerReminderLog>(e =>
        {
            e.HasIndex(x => new { x.OrgId, x.EnvelopeId, x.SentAtUtc });
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
        b.Entity<SignerContact>(e =>
        {
            e.HasIndex(x => new { x.OrgId, x.ContactCode }).IsUnique();
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
        b.Entity<VerifyAuditLog>(e =>
        {
            e.HasIndex(x => new { x.OrgId, x.VerifiedAt });
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
        b.Entity<SignGateTenantVault>(e =>
        {
            e.HasIndex(x => new { x.OrgId, x.VaultCode }).IsUnique();
            e.HasOne(x => x.Certificate).WithMany().HasForeignKey(x => x.CertificateId);
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
        b.Entity<SignGateRequest>(e =>
        {
            e.HasIndex(x => new { x.OrgId, x.RequestCode }).IsUnique();
            e.HasOne(x => x.Certificate).WithMany().HasForeignKey(x => x.CertificateId);
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
        b.Entity<SignGateTsaStamp>(e =>
        {
            e.HasIndex(x => new { x.OrgId, x.StampToken }).IsUnique();
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
        b.Entity<SignGateCrlOcspCheck>(e =>
        {
            e.HasIndex(x => new { x.OrgId, x.CheckedAtUtc });
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
        b.Entity<SignGateWebhookEvent>(e =>
        {
            e.HasIndex(x => new { x.OrgId, x.EventCode }).IsUnique();
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
        b.Entity<UsbTokenSession>(e =>
        {
            e.HasIndex(x => new { x.OrgId, x.SessionCode }).IsUnique();
            e.HasQueryFilter(x => x.OrgId == _orgId);
        });
    }

    public override int SaveChanges() { StampOrg(); return base.SaveChanges(); }
    public override Task<int> SaveChangesAsync(CancellationToken ct = default) { StampOrg(); return base.SaveChangesAsync(ct); }
    /// <summary>Việc nền hoặc link công khai có mã bí mật: ghi thay cho đúng tổ chức sở hữu bản ghi vừa đọc.</summary>
    public void ActAs(Guid orgId) => _tenant.OrgId = orgId;

    private void StampOrg()
    {
        foreach (var e in ChangeTracker.Entries<IOrgOwned>())
            if (e.State == EntityState.Added) e.Entity.OrgId = _tenant.OrgId;   // không nhận mã tổ chức từ thân yêu cầu
            else if (e.State == EntityState.Modified && e.Property(x => x.OrgId).IsModified) e.Entity.OrgId = e.Property(x => x.OrgId).OriginalValue;
    }
}
