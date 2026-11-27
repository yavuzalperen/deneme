using Gecit.Core.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Gecit.Core.Data;

public class GecitDbContext(DbContextOptions<GecitDbContext> options) : DbContext(options)
{
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<UserAccount> Users => Set<UserAccount>();
    public DbSet<PasswordHistory> PasswordHistory => Set<PasswordHistory>();
    public DbSet<TemporaryCredential> TemporaryCredentials => Set<TemporaryCredential>();
    public DbSet<SshPublicKey> SshKeys => Set<SshPublicKey>();
    public DbSet<LegacyIdentity> LegacyIdentities => Set<LegacyIdentity>();
    public DbSet<FolderPermission> FolderPermissions => Set<FolderPermission>();
    public DbSet<PasswordPolicy> PasswordPolicies => Set<PasswordPolicy>();
    public DbSet<CutoverRecord> Cutovers => Set<CutoverRecord>();
    public DbSet<Transfer> Transfers => Set<Transfer>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<WorkflowDefinition> Workflows => Set<WorkflowDefinition>();
    public DbSet<WorkflowStep> WorkflowSteps => Set<WorkflowStep>();
    public DbSet<WorkflowRun> WorkflowRuns => Set<WorkflowRun>();
    public DbSet<WorkflowStepRun> WorkflowStepRuns => Set<WorkflowStepRun>();
    public DbSet<Delivery> Deliveries => Set<Delivery>();
    public DbSet<PartnerEndpoint> Endpoints => Set<PartnerEndpoint>();
    public DbSet<AdminUser> AdminUsers => Set<AdminUser>();
    public DbSet<MigrationItem> MigrationItems => Set<MigrationItem>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Organization>().HasIndex(x => x.Code).IsUnique();
        b.Entity<Organization>().HasIndex(x => x.RootFolder).IsUnique();
        b.Entity<UserAccount>().HasIndex(x => x.Username).IsUnique();
        b.Entity<UserAccount>().HasOne(x => x.Organization).WithMany().HasForeignKey(x => x.OrganizationId);
        b.Entity<PasswordHistory>().HasIndex(x => x.UserId);
        b.Entity<TemporaryCredential>().HasIndex(x => x.UserId);
        b.Entity<SshPublicKey>().HasIndex(x => new { x.UserId, x.Fingerprint }).IsUnique();
        b.Entity<LegacyIdentity>().HasIndex(x => x.LegacyUsername).IsUnique();
        b.Entity<LegacyIdentity>().HasIndex(x => x.UserId);
        b.Entity<FolderPermission>().HasIndex(x => new { x.OrganizationId, x.UserId, x.Path }).IsUnique();
        b.Entity<CutoverRecord>().HasIndex(x => new { x.ScopeType, x.ScopeKey }).IsUnique();
        b.Entity<CutoverRecord>().HasIndex(x => x.ClosureId).IsUnique();
        b.Entity<CutoverRecord>().HasIndex(x => new { x.State, x.NextAttemptAt });
        b.Entity<Transfer>().HasIndex(x => new { x.OrganizationId, x.StartedAt });
        b.Entity<Transfer>().HasIndex(x => x.FileName);
        b.Entity<AuditEvent>().HasIndex(x => new { x.Type, x.Time });
        b.Entity<WorkflowDefinition>().HasMany(x => x.Steps).WithOne().HasForeignKey(x => x.DefinitionId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<WorkflowDefinition>().HasIndex(x => x.LegacyId).IsUnique().HasFilter("[LegacyId] IS NOT NULL");
        b.Entity<WorkflowStep>().HasIndex(x => new { x.DefinitionId, x.Order }).IsUnique();
        b.Entity<WorkflowRun>().HasIndex(x => x.IdempotencyKey).IsUnique();
        b.Entity<WorkflowRun>().HasIndex(x => new { x.State, x.LeaseUntil });
        b.Entity<WorkflowRun>().HasMany(x => x.StepRuns).WithOne().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<WorkflowStepRun>().HasIndex(x => new { x.RunId, x.Order }).IsUnique();
        b.Entity<Delivery>().HasIndex(x => new { x.RunId, x.StepOrder }).IsUnique();
        b.Entity<PartnerEndpoint>().HasIndex(x => new { x.OrganizationId, x.Name }).IsUnique();
        b.Entity<AdminUser>().HasIndex(x => x.Username).IsUnique();
        b.Entity<MigrationItem>().HasIndex(x => new { x.Kind, x.LegacyKey }).IsUnique();
    }

    public static bool IsUniqueViolation(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
            if (e is SqlException sql && (sql.Number == 2601 || sql.Number == 2627)) return true;
        return false;
    }
}
