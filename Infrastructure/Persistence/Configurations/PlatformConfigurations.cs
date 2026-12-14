namespace Infrastructure.Persistence.Configurations;

internal sealed class UserPermissionOverrideConfiguration : IEntityTypeConfiguration<UserPermissionOverride>
{
    public void Configure(EntityTypeBuilder<UserPermissionOverride> b)
    {
        b.ToTable("user_permission_overrides", t =>
            t.HasCheckConstraint("ck_user_permission_overrides_not_self", "user_id <> granted_by_id"));
        b.HasKey(x => x.Id).HasName("pk_user_permission_overrides");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.Permission).HasColumnName("permission").HasMaxLength(128).IsRequired();
        b.Property(x => x.IsGranted).HasColumnName("is_granted");
        b.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(500);
        b.Property(x => x.GrantedById).HasColumnName("granted_by_id");
        b.Property(x => x.ExpiresAtUtc).HasColumnName("expires_at_utc");
        b.Property(x => x.IsActive).HasColumnName("is_active").HasDefaultValue(true);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Ignore(x => x.DomainEvents);

        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_user_permission_overrides_users").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.GrantedById)
            .HasConstraintName("fk_user_permission_overrides_granted_by").OnDelete(DeleteBehavior.Restrict);

        b.HasIndex(x => new { x.UserId, x.Permission }).IsUnique().HasFilter("is_active")
            .HasDatabaseName("ux_user_permission_overrides_user_permission");
        b.HasIndex(x => x.ExpiresAtUtc).HasFilter("expires_at_utc IS NOT NULL")
            .HasDatabaseName("ix_user_permission_overrides_expires_at");
        b.HasIndex(x => x.GrantedById).HasDatabaseName("ix_user_permission_overrides_granted_by_id");
    }
}

internal sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> b)
    {
        b.ToTable("audit_logs");
        b.HasKey(x => x.Id).HasName("pk_audit_logs");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.UserName).HasColumnName("user_name").HasMaxLength(256);
        b.Property(x => x.UserEmail).HasColumnName("user_email").HasMaxLength(256);
        b.Property(x => x.IpAddress).HasColumnName("ip_address").HasMaxLength(50);
        b.Property(x => x.UserAgent).HasColumnName("user_agent").HasMaxLength(500);
        b.Property(x => x.Action).HasColumnName("action").HasConversion<string>().HasMaxLength(100);
        b.Property(x => x.EntityName).HasColumnName("entity_name").HasMaxLength(200).IsRequired();
        b.Property(x => x.EntityId).HasColumnName("entity_id").HasMaxLength(100);
        b.Property(x => x.Module).HasColumnName("module").HasMaxLength(100);
        b.Property(x => x.Description).HasColumnName("description").HasMaxLength(2000);
        b.Property(x => x.OldValues).HasColumnName("old_values").HasColumnType("jsonb");
        b.Property(x => x.NewValues).HasColumnName("new_values").HasColumnType("jsonb");
        b.Property(x => x.ChangedColumns).HasColumnName("changed_columns").HasColumnType("jsonb");
        b.Property(x => x.Outcome).HasColumnName("outcome").HasConversion<string>().HasMaxLength(50);
        b.Property(x => x.FailureReason).HasColumnName("failure_reason").HasMaxLength(2000);
        b.Property(x => x.RequestPath).HasColumnName("request_path").HasMaxLength(2000);
        b.Property(x => x.RequestMethod).HasColumnName("request_method").HasMaxLength(10);
        b.Property(x => x.DurationMs).HasColumnName("duration_ms");
        b.Property(x => x.TimestampUtc).HasColumnName("timestamp_utc");
        b.Property(x => x.IsActive).HasColumnName("is_active").HasDefaultValue(true);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Ignore(x => x.DomainEvents);

        b.HasIndex(x => x.UserId).HasDatabaseName("ix_audit_logs_user_id");
        b.HasIndex(x => x.TimestampUtc).IsDescending().HasDatabaseName("ix_audit_logs_timestamp");
        b.HasIndex(x => x.Action).HasDatabaseName("ix_audit_logs_action");
        b.HasIndex(x => x.Module).HasDatabaseName("ix_audit_logs_module");
        b.HasIndex(x => new { x.EntityName, x.EntityId }).HasDatabaseName("ix_audit_logs_entity");
        b.HasIndex(x => x.Outcome).HasDatabaseName("ix_audit_logs_outcome");
    }
}
