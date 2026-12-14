using Application.Abstractions.Data;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;

namespace Infrastructure.Persistence;

public sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<
        ApplicationUser,
        ApplicationRole,
        Guid,
        IdentityUserClaim<Guid>,
        IdentityUserRole<Guid>,
        IdentityUserLogin<Guid>,
        ApplicationRoleClaim,
        IdentityUserToken<Guid>>(options), IApplicationDbContext
{
    public const string Schema = "lawms";

    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<UserPermissionOverride> UserPermissionOverrides => Set<UserPermissionOverride>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<UserPhoto> UserPhotos => Set<UserPhoto>();
    public DbSet<JobTitle> JobTitles => Set<JobTitle>();
    public DbSet<JobTitleRole> JobTitleRoles => Set<JobTitleRole>();
    public DbSet<UserAvailability> UserAvailability => Set<UserAvailability>();
    public DbSet<LookupItem> LookupItems => Set<LookupItem>();
    public DbSet<AuditEventSetting> AuditEventSettings => Set<AuditEventSetting>();
    public DbSet<AuditEventRecipient> AuditEventRecipients => Set<AuditEventRecipient>();
    public DbSet<AuditRetention> AuditRetention => Set<AuditRetention>();
    public DbSet<AuditSupervision> AuditSupervisions => Set<AuditSupervision>();
    public DbSet<AuditAlert> AuditAlerts => Set<AuditAlert>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        // Identity's own mapping first, then ours overrides names / lengths / indexes (docs 04-schema).
        base.OnModelCreating(builder);
        builder.HasDefaultSchema(Schema);
        builder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
    }
}
