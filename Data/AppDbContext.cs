using Microsoft.EntityFrameworkCore;
using MiniSign.Models;

namespace MiniSign.Data;

public class AppDbContext : DbContext
{
    private readonly Guid _orgId;
    public AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext tenant) : base(options) => _orgId = tenant.OrgId;

    public DbSet<Org> Orgs => Set<Org>();
    public DbSet<Certificate> Certificates => Set<Certificate>();
    public DbSet<SignLog> SignLogs => Set<SignLog>();
    public DbSet<SignEnvelope> SignEnvelopes => Set<SignEnvelope>();
    public DbSet<EnvelopeSigner> EnvelopeSigners => Set<EnvelopeSigner>();
    public DbSet<SignerContact> SignerContacts => Set<SignerContact>();
    public DbSet<VerifyAuditLog> VerifyAuditLogs => Set<VerifyAuditLog>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        if (Database.IsNpgsql()) b.HasDefaultSchema("minisign");
        b.Entity<Org>().HasIndex(x => x.ApiKey).IsUnique();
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
    }

    public override int SaveChanges() { StampOrg(); return base.SaveChanges(); }
    public override Task<int> SaveChangesAsync(CancellationToken ct = default) { StampOrg(); return base.SaveChangesAsync(ct); }
    private void StampOrg()
    {
        foreach (var e in ChangeTracker.Entries<IOrgOwned>())
            if (e.State == EntityState.Added && e.Entity.OrgId == Guid.Empty) e.Entity.OrgId = _orgId;
    }
}
