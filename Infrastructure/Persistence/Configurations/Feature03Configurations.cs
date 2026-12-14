namespace Infrastructure.Persistence.Configurations;

// Feature 03 tables (04-schema): job titles, availability, configuration lists, audit settings.

internal sealed class JobTitleConfiguration : IEntityTypeConfiguration<JobTitle>
{
    public void Configure(EntityTypeBuilder<JobTitle> b)
    {
        b.ToTable("job_titles", t => t.HasCheckConstraint("ck_job_titles_code_format", "code ~ '^[a-z][a-z0-9_]{1,49}$'"));
        b.HasKey(x => x.Id).HasName("pk_job_titles");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Code).HasColumnName("code").HasMaxLength(50).IsRequired();
        b.Property(x => x.NameEn).HasColumnName("name_en").HasMaxLength(150).IsRequired();
        b.Property(x => x.NameAr).HasColumnName("name_ar").HasMaxLength(150).IsRequired();
        b.Property(x => x.DescriptionEn).HasColumnName("description_en").HasMaxLength(500);
        b.Property(x => x.DescriptionAr).HasColumnName("description_ar").HasMaxLength(500);
        b.Property(x => x.IsSystem).HasColumnName("is_system").HasDefaultValue(false);
        b.Property(x => x.SortOrder).HasColumnName("sort_order").HasDefaultValue(0);
        b.Property(x => x.IsActive).HasColumnName("is_active").HasDefaultValue(true);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Ignore(x => x.DomainEvents);

        b.HasIndex(x => x.Code).IsUnique().HasDatabaseName("ux_job_titles_code");
        // ux_job_titles_name_en (lower(name_en)) is an expression index created in the migration.
        b.HasIndex(x => x.NameAr).IsUnique().HasDatabaseName("ux_job_titles_name_ar");
    }
}

internal sealed class JobTitleRoleConfiguration : IEntityTypeConfiguration<JobTitleRole>
{
    public void Configure(EntityTypeBuilder<JobTitleRole> b)
    {
        b.ToTable("job_title_roles");
        b.HasKey(x => new { x.JobTitleId, x.RoleId }).HasName("pk_job_title_roles");
        b.Property(x => x.JobTitleId).HasColumnName("job_title_id");
        b.Property(x => x.RoleId).HasColumnName("role_id");
        b.HasOne<JobTitle>().WithMany().HasForeignKey(x => x.JobTitleId)
            .HasConstraintName("fk_job_title_roles_job_titles").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationRole>().WithMany().HasForeignKey(x => x.RoleId)
            .HasConstraintName("fk_job_title_roles_roles").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.RoleId).HasDatabaseName("ix_job_title_roles_role_id");
    }
}

internal sealed class UserAvailabilityConfiguration : IEntityTypeConfiguration<UserAvailability>
{
    public void Configure(EntityTypeBuilder<UserAvailability> b)
    {
        b.ToTable("user_availability");
        b.HasKey(x => x.UserId).HasName("pk_user_availability");
        b.Property(x => x.UserId).HasColumnName("user_id").ValueGeneratedNever();
        b.Property(x => x.AvailableFrom).HasColumnName("available_from");
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_user_availability_users").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_user_availability_updated_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.AvailableFrom).HasFilter("available_from IS NOT NULL")
            .HasDatabaseName("ix_user_availability_available_from");
        b.HasIndex(x => x.UpdatedById).HasDatabaseName("ix_user_availability_updated_by_id");
    }
}

internal sealed class LookupItemConfiguration : IEntityTypeConfiguration<LookupItem>
{
    public void Configure(EntityTypeBuilder<LookupItem> b)
    {
        b.ToTable("lookup_items", t =>
        {
            t.HasCheckConstraint("ck_lookup_items_list_key_format", "list_key ~ '^[a-z][a-z0-9_]{1,49}$'");
            t.HasCheckConstraint("ck_lookup_items_code_format", "code ~ '^[a-z][a-z0-9_]{1,49}$'");
            t.HasCheckConstraint("ck_lookup_items_color_format", "color IS NULL OR color ~ '^#[0-9A-Fa-f]{6}$'");
        });
        b.HasKey(x => x.Id).HasName("pk_lookup_items");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.ListKey).HasColumnName("list_key").HasMaxLength(50).IsRequired();
        b.Property(x => x.Code).HasColumnName("code").HasMaxLength(50).IsRequired();
        b.Property(x => x.NameEn).HasColumnName("name_en").HasMaxLength(150).IsRequired();
        b.Property(x => x.NameAr).HasColumnName("name_ar").HasMaxLength(150).IsRequired();
        b.Property(x => x.Color).HasColumnName("color").HasMaxLength(7).IsFixedLength();
        b.Property(x => x.SortOrder).HasColumnName("sort_order").HasDefaultValue(0);
        b.Property(x => x.IsSystem).HasColumnName("is_system").HasDefaultValue(false);
        b.Property(x => x.IsActive).HasColumnName("is_active").HasDefaultValue(true);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Ignore(x => x.DomainEvents);

        b.HasIndex(x => new { x.ListKey, x.Code }).IsUnique().HasDatabaseName("ux_lookup_items_list_code");
        b.HasIndex(x => new { x.ListKey, x.NameAr }).IsUnique().HasDatabaseName("ux_lookup_items_list_name_ar");
        b.HasAlternateKey(x => new { x.Id, x.ListKey }).HasName("ux_lookup_items_id_list");   // target of typed FKs later
        b.HasIndex(x => new { x.ListKey, x.SortOrder }).HasFilter("is_active").HasDatabaseName("ix_lookup_items_list_sort");
        // ux_lookup_items_list_name_en (list_key, lower(name_en)) is created in the migration (expression index).
    }
}

internal sealed class AuditEventSettingConfiguration : IEntityTypeConfiguration<AuditEventSetting>
{
    public void Configure(EntityTypeBuilder<AuditEventSetting> b)
    {
        b.ToTable("audit_event_settings");
        b.HasKey(x => x.Action).HasName("pk_audit_event_settings");
        b.Property(x => x.Action).HasColumnName("action").HasMaxLength(100);
        b.Property(x => x.IsEnabled).HasColumnName("is_enabled");
        b.Property(x => x.NotifyActorSupervisors).HasColumnName("notify_actor_supervisors").HasDefaultValue(false);
        b.Property(x => x.AlertsCustomized).HasColumnName("alerts_customized").HasDefaultValue(false);
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_audit_event_settings_updated_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.UpdatedById).HasDatabaseName("ix_audit_event_settings_updated_by_id");
    }
}

internal sealed class AuditEventRecipientConfiguration : IEntityTypeConfiguration<AuditEventRecipient>
{
    public void Configure(EntityTypeBuilder<AuditEventRecipient> b)
    {
        b.ToTable("audit_event_recipients", t =>
            t.HasCheckConstraint("ck_audit_event_recipients_one_target", "(role_id IS NULL) <> (user_id IS NULL)"));
        b.HasKey(x => x.Id).HasName("pk_audit_event_recipients");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Action).HasColumnName("action").HasMaxLength(100).IsRequired();
        b.Property(x => x.RoleId).HasColumnName("role_id");
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.HasOne<ApplicationRole>().WithMany().HasForeignKey(x => x.RoleId)
            .HasConstraintName("fk_audit_event_recipients_roles").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_audit_event_recipients_users").OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.Action, x.RoleId }).IsUnique().HasFilter("role_id IS NOT NULL")
            .HasDatabaseName("ux_audit_event_recipients_role");
        b.HasIndex(x => new { x.Action, x.UserId }).IsUnique().HasFilter("user_id IS NOT NULL")
            .HasDatabaseName("ux_audit_event_recipients_user");
        b.HasIndex(x => x.RoleId).HasDatabaseName("ix_audit_event_recipients_role_id");
        b.HasIndex(x => x.UserId).HasDatabaseName("ix_audit_event_recipients_user_id");
    }
}

internal sealed class AuditRetentionConfiguration : IEntityTypeConfiguration<AuditRetention>
{
    public void Configure(EntityTypeBuilder<AuditRetention> b)
    {
        b.ToTable("audit_retention", t =>
            t.HasCheckConstraint("ck_audit_retention_min", "retention_days IS NULL OR retention_days >= 365"));
        b.HasKey(x => x.Module).HasName("pk_audit_retention");
        b.Property(x => x.Module).HasColumnName("module").HasMaxLength(100);
        b.Property(x => x.RetentionDays).HasColumnName("retention_days");
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_audit_retention_updated_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.UpdatedById).HasDatabaseName("ix_audit_retention_updated_by_id");
    }
}

internal sealed class AuditSupervisionConfiguration : IEntityTypeConfiguration<AuditSupervision>
{
    public void Configure(EntityTypeBuilder<AuditSupervision> b)
    {
        b.ToTable("audit_supervisions", t =>
            t.HasCheckConstraint("ck_audit_supervisions_not_self", "supervisor_user_id <> employee_user_id"));
        b.HasKey(x => new { x.SupervisorUserId, x.EmployeeUserId }).HasName("pk_audit_supervisions");
        b.Property(x => x.SupervisorUserId).HasColumnName("supervisor_user_id");
        b.Property(x => x.EmployeeUserId).HasColumnName("employee_user_id");
        b.Property(x => x.CreatedById).HasColumnName("created_by_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.SupervisorUserId)
            .HasConstraintName("fk_audit_supervisions_supervisor").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.EmployeeUserId)
            .HasConstraintName("fk_audit_supervisions_employee").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById)
            .HasConstraintName("fk_audit_supervisions_created_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.EmployeeUserId).HasDatabaseName("ix_audit_supervisions_employee");
        b.HasIndex(x => x.CreatedById).HasDatabaseName("ix_audit_supervisions_created_by_id");
    }
}

internal sealed class AuditAlertConfiguration : IEntityTypeConfiguration<AuditAlert>
{
    public void Configure(EntityTypeBuilder<AuditAlert> b)
    {
        b.ToTable("audit_alerts", t =>
            t.HasCheckConstraint("ck_audit_alerts_status", "status IN ('queued','sent','failed')"));
        b.HasKey(x => x.Id).HasName("pk_audit_alerts");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.AuditLogId).HasColumnName("audit_log_id");
        b.Property(x => x.RecipientUserId).HasColumnName("recipient_user_id");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        b.Property(x => x.Attempts).HasColumnName("attempts").HasDefaultValue((short)0);
        b.Property(x => x.LastError).HasColumnName("last_error").HasMaxLength(500);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.SentAtUtc).HasColumnName("sent_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RecipientUserId)
            .HasConstraintName("fk_audit_alerts_recipient").OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.Status, x.CreatedAtUtc }).HasFilter("status <> 'sent'").HasDatabaseName("ix_audit_alerts_status");
        b.HasIndex(x => x.RecipientUserId).HasDatabaseName("ix_audit_alerts_recipient_user_id");
    }
}
