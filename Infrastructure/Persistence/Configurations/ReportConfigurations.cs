namespace Infrastructure.Persistence.Configurations;

// Feature 09 tables (04-schema §2 + 09 §4). Every foreign key has an index (same rule as Features 03–08).
// report_counters, the version trigger, the trigram index and the permission grants are created in the migration (raw SQL).

internal sealed class ReportTemplateConfiguration : IEntityTypeConfiguration<ReportTemplate>
{
    public void Configure(EntityTypeBuilder<ReportTemplate> b)
    {
        b.ToTable("report_templates", t =>
        {
            t.HasCheckConstraint("ck_report_templates_attachments", "cardinality(required_attachments) <= 10");
            t.HasCheckConstraint("ck_report_templates_description", "char_length(description) <= 1000");
        });
        b.HasKey(x => x.Id).HasName("pk_report_templates");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.NameEn).HasColumnName("name_en").HasMaxLength(ReportLimits.TemplateNameMax).IsRequired();
        b.Property(x => x.NameAr).HasColumnName("name_ar").HasMaxLength(ReportLimits.TemplateNameMax).IsRequired();
        b.Property(x => x.Description).HasColumnName("description");
        b.Property(x => x.ReportTypeId).HasColumnName("report_type_id");
        b.PrimitiveCollection(x => x.RequiredAttachments).HasColumnName("required_attachments").HasDefaultValueSql("'{}'::text[]");
        b.Property(x => x.IsActive).HasColumnName("is_active");
        b.Property(x => x.TemplateVersion).HasColumnName("template_version");
        b.Property(x => x.CreatedById).HasColumnName("created_by_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Property(x => x.Version).IsRowVersion();

        b.HasMany(x => x.Sections).WithOne().HasForeignKey(s => s.TemplateId)
            .HasConstraintName("fk_report_template_sections_templates").OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Sections).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_sections");
        b.HasMany(x => x.Steps).WithOne().HasForeignKey(s => s.TemplateId)
            .HasConstraintName("fk_report_template_steps_templates").OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Steps).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_steps");

        b.HasOne<LookupItem>().WithMany().HasForeignKey(x => x.ReportTypeId)
            .HasConstraintName("fk_report_templates_type").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById)
            .HasConstraintName("fk_report_templates_created_by").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_report_templates_updated_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.ReportTypeId).HasDatabaseName("ix_report_templates_type");
        b.HasIndex(x => x.CreatedById).HasDatabaseName("ix_report_templates_created_by");
        b.HasIndex(x => x.UpdatedById).HasDatabaseName("ix_report_templates_updated_by");
        // ux_report_templates_name_en (lower) / _name_ar WHERE is_active are created in the migration.
    }
}

internal sealed class ReportTemplateSectionConfiguration : IEntityTypeConfiguration<ReportTemplateSection>
{
    public void Configure(EntityTypeBuilder<ReportTemplateSection> b)
    {
        b.ToTable("report_template_sections", t =>
        {
            t.HasCheckConstraint("ck_report_template_sections_kind", "kind IN ('text','recommendations')");
            t.HasCheckConstraint("ck_report_template_sections_default", "char_length(default_text) <= 20000");
        });
        b.HasKey(x => x.Id).HasName("pk_report_template_sections");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.TemplateId).HasColumnName("template_id");
        b.Property(x => x.Position).HasColumnName("position");
        b.Property(x => x.Key).HasColumnName("key").HasMaxLength(40).IsRequired();
        b.Property(x => x.TitleEn).HasColumnName("title_en").HasMaxLength(ReportLimits.SectionTitleMax).IsRequired();
        b.Property(x => x.TitleAr).HasColumnName("title_ar").HasMaxLength(ReportLimits.SectionTitleMax).IsRequired();
        b.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(20).IsRequired();
        b.Property(x => x.IsRequired).HasColumnName("is_required");
        b.Property(x => x.Guidance).HasColumnName("guidance").HasMaxLength(ReportLimits.GuidanceMax);
        b.Property(x => x.DefaultText).HasColumnName("default_text");
        b.HasIndex(x => new { x.TemplateId, x.Key }).IsUnique().HasDatabaseName("ux_report_template_sections_key");
        b.HasIndex(x => new { x.TemplateId, x.Position }).IsUnique().HasDatabaseName("ux_report_template_sections_position");
        b.HasIndex(x => x.TemplateId).IsUnique().HasFilter("kind = 'recommendations'").HasDatabaseName("ux_report_template_sections_one_recs");
    }
}

internal sealed class ReportTemplateStepConfiguration : IEntityTypeConfiguration<ReportTemplateStep>
{
    public void Configure(EntityTypeBuilder<ReportTemplateStep> b)
    {
        b.ToTable("report_template_steps", t =>
        {
            t.HasCheckConstraint("ck_report_template_steps_position", "position BETWEEN 1 AND 3");
            t.HasCheckConstraint("ck_report_template_steps_who", "(role_id IS NULL) <> (user_id IS NULL)");
        });
        b.HasKey(x => x.Id).HasName("pk_report_template_steps");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.TemplateId).HasColumnName("template_id");
        b.Property(x => x.Position).HasColumnName("position");
        b.Property(x => x.NameEn).HasColumnName("name_en").HasMaxLength(ReportLimits.SectionTitleMax).IsRequired();
        b.Property(x => x.NameAr).HasColumnName("name_ar").HasMaxLength(ReportLimits.SectionTitleMax).IsRequired();
        b.Property(x => x.RoleId).HasColumnName("role_id");
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.HasOne<ApplicationRole>().WithMany().HasForeignKey(x => x.RoleId)
            .HasConstraintName("fk_report_template_steps_role").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_report_template_steps_user").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.TemplateId, x.Position }).IsUnique().HasDatabaseName("ux_report_template_steps_position");
        b.HasIndex(x => x.RoleId).HasFilter("role_id IS NOT NULL").HasDatabaseName("ix_report_template_steps_role");
        b.HasIndex(x => x.UserId).HasFilter("user_id IS NOT NULL").HasDatabaseName("ix_report_template_steps_user");
    }
}

internal sealed class ReportConfiguration : IEntityTypeConfiguration<Report>
{
    public void Configure(EntityTypeBuilder<Report> b)
    {
        b.ToTable("reports", t =>
        {
            t.HasCheckConstraint("ck_reports_level", "level IN ('internal','confidential','restricted')");
            t.HasCheckConstraint("ck_reports_effective_level", "effective_level IN ('internal','confidential','restricted')");
            t.HasCheckConstraint("ck_reports_status", "status IN ('draft','in_approval','approved','issued','cancelled')");
            t.HasCheckConstraint("ck_reports_step", "(status = 'in_approval') = (current_step IS NOT NULL)");
            t.HasCheckConstraint("ck_reports_issued", "(status = 'issued') = (issued_on IS NOT NULL) OR status IN ('draft','in_approval')");
            t.HasCheckConstraint("ck_reports_archived", "archived_at_utc IS NULL OR status IN ('issued','cancelled')");
            t.HasCheckConstraint("ck_reports_archived_by", "(archived_at_utc IS NULL) = (archived_by_id IS NULL)");
        });
        b.HasKey(x => x.Id).HasName("pk_reports");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Reference).HasColumnName("reference").HasMaxLength(20).IsRequired();
        b.Property(x => x.ReferenceYear).HasColumnName("reference_year");
        b.Property(x => x.ReferenceNumber).HasColumnName("reference_number");
        b.Property(x => x.Title).HasColumnName("title").HasMaxLength(ReportLimits.TitleMax).IsRequired();
        b.Property(x => x.AddressedTo).HasColumnName("addressed_to").HasMaxLength(ReportLimits.AddressedToMax);
        b.Property(x => x.ReportTypeId).HasColumnName("report_type_id");
        b.Property(x => x.TemplateId).HasColumnName("template_id");
        b.Property(x => x.TemplateVersion).HasColumnName("template_version");
        b.Property(x => x.WorkItemId).HasColumnName("work_item_id");
        b.Property(x => x.TaskId).HasColumnName("task_id");
        b.Property(x => x.AuthorId).HasColumnName("author_id");
        b.Property(x => x.Level).HasColumnName("level").HasMaxLength(12).IsRequired();
        b.Property(x => x.EffectiveLevel).HasColumnName("effective_level").HasMaxLength(12).IsRequired();
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(12).IsRequired();
        b.Property(x => x.VersionNumber).HasColumnName("version_number");
        b.Property(x => x.Round).HasColumnName("round");
        b.Property(x => x.ReturnsCount).HasColumnName("returns_count");
        b.Property(x => x.CurrentStep).HasColumnName("current_step");
        b.Property(x => x.ApprovedVersion).HasColumnName("approved_version");
        b.Property(x => x.DueDate).HasColumnName("due_date");
        b.Property(x => x.IssuedOn).HasColumnName("issued_on");
        b.Property(x => x.IssuedById).HasColumnName("issued_by_id");
        b.Property(x => x.StatusReason).HasColumnName("status_reason").HasMaxLength(ReportLimits.ReasonMax);
        b.Property(x => x.CreatedById).HasColumnName("created_by_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Property(x => x.ArchivedAtUtc).HasColumnName("archived_at_utc");
        b.Property(x => x.ArchivedById).HasColumnName("archived_by_id");
        b.Property(x => x.ArchiveReason).HasColumnName("archive_reason").HasMaxLength(ReportLimits.ReasonMax);
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.IsArchived);
        b.Ignore(x => x.IsOpen);
        b.Ignore(x => x.HasSteps);
        b.Ignore(x => x.IsRevision);
        b.Ignore(x => x.Current);

        b.HasMany(x => x.People).WithOne().HasForeignKey(p => p.ReportId)
            .HasConstraintName("fk_report_people_reports").OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.People).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_people");
        b.HasMany(x => x.Sections).WithOne().HasForeignKey(s => s.ReportId)
            .HasConstraintName("fk_report_sections_reports").OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Sections).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_sections");
        b.HasMany(x => x.Recommendations).WithOne().HasForeignKey(r => r.ReportId)
            .HasConstraintName("fk_report_recommendations_reports").OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Recommendations).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_recommendations");
        b.HasMany(x => x.ApprovalSteps).WithOne().HasForeignKey(s => s.ReportId)
            .HasConstraintName("fk_report_approval_steps_reports").OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.ApprovalSteps).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_steps");

        b.HasOne<LookupItem>().WithMany().HasForeignKey(x => x.ReportTypeId)
            .HasConstraintName("fk_reports_type").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ReportTemplate>().WithMany().HasForeignKey(x => x.TemplateId)
            .HasConstraintName("fk_reports_template").OnDelete(DeleteBehavior.SetNull);
        b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId)
            .HasConstraintName("fk_reports_work_items").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.TaskId)
            .HasConstraintName("fk_reports_tasks").OnDelete(DeleteBehavior.SetNull);
        foreach (var (prop, name) in new (System.Linq.Expressions.Expression<Func<Report, object?>>, string)[]
                 {
                     (x => x.AuthorId, "author"), (x => x.IssuedById, "issued_by"), (x => x.CreatedById, "created_by"), (x => x.ArchivedById, "archived_by"),
                 })
            b.HasOne<ApplicationUser>().WithMany().HasForeignKey(prop).HasConstraintName($"fk_reports_{name}").OnDelete(DeleteBehavior.Restrict);

        b.HasIndex(x => x.Reference).IsUnique().HasDatabaseName("ux_reports_reference");
        b.HasIndex(x => new { x.ReferenceYear, x.ReferenceNumber }).IsUnique().HasDatabaseName("ux_reports_year_number");
        b.HasIndex(x => new { x.AuthorId, x.Status }).HasFilter("archived_at_utc IS NULL").HasDatabaseName("ix_reports_author_status");
        b.HasIndex(x => x.WorkItemId).HasFilter("work_item_id IS NOT NULL").HasDatabaseName("ix_reports_item");
        b.HasIndex(x => x.TaskId).HasFilter("task_id IS NOT NULL").HasDatabaseName("ix_reports_task");
        b.HasIndex(x => new { x.Status, x.CreatedAtUtc }).IsDescending(false, true).HasFilter("archived_at_utc IS NULL")
            .HasDatabaseName("ix_reports_status_created");
        b.HasIndex(x => new { x.EffectiveLevel, x.Id }).HasFilter("effective_level <> 'internal'").HasDatabaseName("ix_reports_effective_level");
        b.HasIndex(x => x.DueDate).HasFilter("due_date IS NOT NULL AND status IN ('draft','in_approval')").HasDatabaseName("ix_reports_open_due");
        b.HasIndex(x => x.ReportTypeId).HasDatabaseName("ix_reports_type");
        b.HasIndex(x => x.TemplateId).HasFilter("template_id IS NOT NULL").HasDatabaseName("ix_reports_template");
        b.HasIndex(x => x.IssuedById).HasFilter("issued_by_id IS NOT NULL").HasDatabaseName("ix_reports_issued_by");
        b.HasIndex(x => x.CreatedById).HasDatabaseName("ix_reports_created_by");
        b.HasIndex(x => x.ArchivedById).HasFilter("archived_by_id IS NOT NULL").HasDatabaseName("ix_reports_archived_by");
        // ix_reports_title_trgm (GIN pg_trgm) and ix_reports_reference_lower are created in the migration.
    }
}

internal sealed class ReportPersonConfiguration : IEntityTypeConfiguration<ReportPerson>
{
    public void Configure(EntityTypeBuilder<ReportPerson> b)
    {
        b.ToTable("report_people", t => t.HasCheckConstraint("ck_report_people_role", "role IN ('author','contributor','reader')"));
        b.HasKey(x => new { x.ReportId, x.UserId }).HasName("pk_report_people");
        b.Property(x => x.ReportId).HasColumnName("report_id");
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.Role).HasColumnName("role").HasMaxLength(12).IsRequired();
        b.Property(x => x.AddedById).HasColumnName("added_by_id");
        b.Property(x => x.AddedAtUtc).HasColumnName("added_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_report_people_users").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AddedById)
            .HasConstraintName("fk_report_people_added_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.UserId, x.ReportId }).HasDatabaseName("ix_report_people_user");
        b.HasIndex(x => x.AddedById).HasDatabaseName("ix_report_people_added_by");
    }
}

internal sealed class ReportSectionConfiguration : IEntityTypeConfiguration<ReportSection>
{
    public void Configure(EntityTypeBuilder<ReportSection> b)
    {
        b.ToTable("report_sections", t =>
        {
            t.HasCheckConstraint("ck_report_sections_kind", "kind IN ('text','recommendations')");
            t.HasCheckConstraint("ck_report_sections_body", "body IS NULL OR char_length(body) <= 50000");
        });
        b.HasKey(x => x.Id).HasName("pk_report_sections");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.ReportId).HasColumnName("report_id");
        b.Property(x => x.Position).HasColumnName("position");
        b.Property(x => x.Key).HasColumnName("key").HasMaxLength(40).IsRequired();
        b.Property(x => x.TitleEn).HasColumnName("title_en").HasMaxLength(ReportLimits.SectionTitleMax).IsRequired();
        b.Property(x => x.TitleAr).HasColumnName("title_ar").HasMaxLength(ReportLimits.SectionTitleMax).IsRequired();
        b.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(20).IsRequired();
        b.Property(x => x.IsRequired).HasColumnName("is_required");
        b.Property(x => x.Guidance).HasColumnName("guidance").HasMaxLength(ReportLimits.GuidanceMax);
        b.Property(x => x.Body).HasColumnName("body");
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_report_sections_updated_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ReportId, x.Key }).IsUnique().HasDatabaseName("ux_report_sections_key");
        b.HasIndex(x => x.UpdatedById).HasFilter("updated_by_id IS NOT NULL").HasDatabaseName("ix_report_sections_updated_by");
    }
}

internal sealed class ReportRecommendationConfiguration : IEntityTypeConfiguration<ReportRecommendation>
{
    public void Configure(EntityTypeBuilder<ReportRecommendation> b)
    {
        b.ToTable("report_recommendations", t => t.HasCheckConstraint("ck_report_recommendations_follow_up",
            "(follow_up_task_id IS NULL) OR (follow_up_by_id IS NOT NULL AND follow_up_at_utc IS NOT NULL)"));
        b.HasKey(x => x.Id).HasName("pk_report_recommendations");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.ReportId).HasColumnName("report_id");
        b.Property(x => x.Position).HasColumnName("position");
        b.Property(x => x.Text).HasColumnName("text").HasMaxLength(ReportLimits.RecommendationMax).IsRequired();
        b.Property(x => x.FirstVersion).HasColumnName("first_version");
        b.Property(x => x.LastVersion).HasColumnName("last_version");
        b.Property(x => x.FollowUpTaskId).HasColumnName("follow_up_task_id");
        b.Property(x => x.FollowUpById).HasColumnName("follow_up_by_id");
        b.Property(x => x.FollowUpAtUtc).HasColumnName("follow_up_at_utc");
        b.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.FollowUpTaskId)
            .HasConstraintName("fk_report_recommendations_task").OnDelete(DeleteBehavior.SetNull);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.FollowUpById)
            .HasConstraintName("fk_report_recommendations_follow_up_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ReportId, x.Position }).HasDatabaseName("ix_report_recommendations_report");
        b.HasIndex(x => x.FollowUpTaskId).IsUnique().HasFilter("follow_up_task_id IS NOT NULL").HasDatabaseName("ux_report_recommendations_task");
        b.HasIndex(x => x.FollowUpById).HasFilter("follow_up_by_id IS NOT NULL").HasDatabaseName("ix_report_recommendations_follow_up_by");
    }
}

internal sealed class ReportApprovalStepConfiguration : IEntityTypeConfiguration<ReportApprovalStep>
{
    public void Configure(EntityTypeBuilder<ReportApprovalStep> b)
    {
        b.ToTable("report_approval_steps", t => t.HasCheckConstraint("ck_report_approval_steps_who", "(role_id IS NULL) <> (user_id IS NULL)"));
        b.HasKey(x => x.Id).HasName("pk_report_approval_steps");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.ReportId).HasColumnName("report_id");
        b.Property(x => x.Position).HasColumnName("position");
        b.Property(x => x.NameEn).HasColumnName("name_en").HasMaxLength(ReportLimits.SectionTitleMax).IsRequired();
        b.Property(x => x.NameAr).HasColumnName("name_ar").HasMaxLength(ReportLimits.SectionTitleMax).IsRequired();
        b.Property(x => x.RoleId).HasColumnName("role_id");
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.ApproverId).HasColumnName("approver_id");
        b.HasOne<ApplicationRole>().WithMany().HasForeignKey(x => x.RoleId)
            .HasConstraintName("fk_report_approval_steps_role").OnDelete(DeleteBehavior.SetNull);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_report_approval_steps_user").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ApproverId)
            .HasConstraintName("fk_report_approval_steps_approver").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ReportId, x.Position }).IsUnique().HasDatabaseName("ux_report_approval_steps_position");
        b.HasIndex(x => x.RoleId).HasFilter("role_id IS NOT NULL").HasDatabaseName("ix_report_approval_steps_role");
        b.HasIndex(x => x.UserId).HasFilter("user_id IS NOT NULL").HasDatabaseName("ix_report_approval_steps_user");
        b.HasIndex(x => x.ApproverId).HasFilter("approver_id IS NOT NULL").HasDatabaseName("ix_report_approval_steps_approver");
    }
}

internal sealed class ReportVersionConfiguration : IEntityTypeConfiguration<ReportVersion>
{
    public void Configure(EntityTypeBuilder<ReportVersion> b)
    {
        b.ToTable("report_versions", t => t.HasCheckConstraint("ck_report_versions_status", "status IN ('submitted','approved','superseded','discarded')"));
        b.HasKey(x => new { x.ReportId, x.VersionNumber }).HasName("pk_report_versions");
        b.Property(x => x.ReportId).HasColumnName("report_id");
        b.Property(x => x.VersionNumber).HasColumnName("version_number");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(12).IsRequired();
        b.Property(x => x.Snapshot).HasColumnName("snapshot").HasColumnType("jsonb").IsRequired();
        b.Property(x => x.RevisionReason).HasColumnName("revision_reason").HasMaxLength(ReportLimits.ReasonMax);
        b.Property(x => x.Rounds).HasColumnName("rounds");
        b.Property(x => x.Returns).HasColumnName("returns");
        b.Property(x => x.SubmittedAtUtc).HasColumnName("submitted_at_utc");
        b.Property(x => x.SubmittedById).HasColumnName("submitted_by_id");
        b.Property(x => x.ApprovedAtUtc).HasColumnName("approved_at_utc");
        b.Property(x => x.ApprovedById).HasColumnName("approved_by_id");
        b.Property(x => x.IssuedOn).HasColumnName("issued_on");
        b.Ignore(x => x.IsApproved);
        b.HasOne<Report>().WithMany().HasForeignKey(x => x.ReportId)
            .HasConstraintName("fk_report_versions_reports").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.SubmittedById)
            .HasConstraintName("fk_report_versions_submitted_by").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ApprovedById)
            .HasConstraintName("fk_report_versions_approved_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.SubmittedById).HasDatabaseName("ix_report_versions_submitted_by");
        b.HasIndex(x => x.ApprovedById).HasFilter("approved_by_id IS NOT NULL").HasDatabaseName("ix_report_versions_approved_by");
    }
}

internal sealed class ReportApprovalHistoryConfiguration : IEntityTypeConfiguration<ReportApprovalHistory>
{
    public void Configure(EntityTypeBuilder<ReportApprovalHistory> b)
    {
        b.ToTable("report_approval_history", t => t.HasCheckConstraint("ck_report_approval_history_action",
            "action IN ('submitted','approved','returned','recalled','approver_changed','finalised')"));
        b.HasKey(x => x.Id).HasName("pk_report_approval_history");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.ReportId).HasColumnName("report_id");
        b.Property(x => x.VersionNumber).HasColumnName("version_number");
        b.Property(x => x.Position).HasColumnName("position");
        b.Property(x => x.Action).HasColumnName("action").HasMaxLength(20).IsRequired();
        b.Property(x => x.ActorId).HasColumnName("actor_id");
        b.Property(x => x.ApproverId).HasColumnName("approver_id");
        b.Property(x => x.Note).HasColumnName("note").HasMaxLength(ReportLimits.NoteMax);
        b.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc");
        b.HasOne<Report>().WithMany().HasForeignKey(x => x.ReportId)
            .HasConstraintName("fk_report_approval_history_reports").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorId)
            .HasConstraintName("fk_report_approval_history_actor").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ApproverId)
            .HasConstraintName("fk_report_approval_history_approver").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ReportId, x.OccurredAtUtc }).HasDatabaseName("ix_report_approval_history_report");
        b.HasIndex(x => x.ActorId).HasDatabaseName("ix_report_approval_history_actor");
        b.HasIndex(x => x.ApproverId).HasFilter("approver_id IS NOT NULL").HasDatabaseName("ix_report_approval_history_approver");
    }
}

internal sealed class ReportActivityConfiguration : IEntityTypeConfiguration<ReportActivity>
{
    public void Configure(EntityTypeBuilder<ReportActivity> b)
    {
        b.ToTable("report_activities");
        b.HasKey(x => x.Id).HasName("pk_report_activities");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.ReportId).HasColumnName("report_id");
        b.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(40).IsRequired();
        b.Property(x => x.ActorId).HasColumnName("actor_id");
        b.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc");
        b.Property(x => x.Data).HasColumnName("data").HasColumnType("jsonb").IsRequired();
        b.HasOne<Report>().WithMany().HasForeignKey(x => x.ReportId)
            .HasConstraintName("fk_report_activities_reports").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorId)
            .HasConstraintName("fk_report_activities_actor").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ReportId, x.OccurredAtUtc, x.Id }).IsDescending(false, true, true).HasDatabaseName("ix_report_activities_report");
        b.HasIndex(x => x.ActorId).HasDatabaseName("ix_report_activities_actor");
    }
}

internal sealed class ReportCommentConfiguration : IEntityTypeConfiguration<ReportComment>
{
    public void Configure(EntityTypeBuilder<ReportComment> b)
    {
        b.ToTable("report_comments", t => t.HasCheckConstraint("ck_report_comments_body", "(deleted_at_utc IS NULL) = (body IS NOT NULL)"));
        b.HasKey(x => x.Id).HasName("pk_report_comments");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.ReportId).HasColumnName("report_id");
        b.Property(x => x.AuthorId).HasColumnName("author_id");
        b.Property(x => x.Body).HasColumnName("body").HasMaxLength(TaskLimits.CommentMax);
        b.PrimitiveCollection(x => x.MentionedUserIds).HasColumnName("mentioned_user_ids").HasDefaultValueSql("'{}'::uuid[]");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.EditedAtUtc).HasColumnName("edited_at_utc");
        b.Property(x => x.DeletedAtUtc).HasColumnName("deleted_at_utc");
        b.Ignore(x => x.IsDeleted);
        b.HasOne<Report>().WithMany().HasForeignKey(x => x.ReportId)
            .HasConstraintName("fk_report_comments_reports").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AuthorId)
            .HasConstraintName("fk_report_comments_author").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ReportId, x.CreatedAtUtc, x.Id }).HasDatabaseName("ix_report_comments_report");
        b.HasIndex(x => x.AuthorId).HasDatabaseName("ix_report_comments_author");
    }
}

internal sealed class ReportAttachmentConfiguration : IEntityTypeConfiguration<ReportAttachment>
{
    public void Configure(EntityTypeBuilder<ReportAttachment> b)
    {
        b.ToTable("report_attachments", t =>
        {
            t.HasCheckConstraint("ck_report_attachments_kind", "kind IN ('pdf','word','excel','powerpoint','markdown','text','csv','image')");
            t.HasCheckConstraint("ck_report_attachments_scan", "scan_status IN ('clean','pending','skipped')");
            t.HasCheckConstraint("ck_report_attachments_size", "size_bytes > 0");
            t.HasCheckConstraint("ck_report_attachments_removed", "(removed_at_utc IS NULL) = (removed_by_id IS NULL)");
        });
        b.HasKey(x => x.Id).HasName("pk_report_attachments");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.ReportId).HasColumnName("report_id");
        b.Property(x => x.OriginalName).HasColumnName("original_name").HasMaxLength(WorkItemLimits.FileNameMax).IsRequired();
        b.Property(x => x.Extension).HasColumnName("extension").HasMaxLength(10).IsRequired();
        b.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(10).IsRequired();
        b.Property(x => x.ContentType).HasColumnName("content_type").HasMaxLength(120).IsRequired();
        b.Property(x => x.SizeBytes).HasColumnName("size_bytes");
        b.Property(x => x.Sha256).HasColumnName("sha256").HasMaxLength(64).IsFixedLength().IsRequired();
        b.Property(x => x.StorageKey).HasColumnName("storage_key").HasMaxLength(100).IsRequired();
        b.Property(x => x.Description).HasColumnName("description").HasMaxLength(WorkItemLimits.AttachmentDescriptionMax);
        b.Property(x => x.ScanStatus).HasColumnName("scan_status").HasMaxLength(10).IsRequired();
        b.Property(x => x.ScanEngine).HasColumnName("scan_engine").HasMaxLength(60);
        b.Property(x => x.ScannedAtUtc).HasColumnName("scanned_at_utc");
        b.Property(x => x.UploadedById).HasColumnName("uploaded_by_id");
        b.Property(x => x.UploadedAtUtc).HasColumnName("uploaded_at_utc");
        b.Property(x => x.RemovedAtUtc).HasColumnName("removed_at_utc");
        b.Property(x => x.RemovedById).HasColumnName("removed_by_id");
        b.Property(x => x.RemovalReason).HasColumnName("removal_reason").HasMaxLength(ReportLimits.ReasonMax);
        b.Property(x => x.PurgedAtUtc).HasColumnName("purged_at_utc");
        b.Ignore(x => x.IsRemoved);
        b.HasOne<Report>().WithMany().HasForeignKey(x => x.ReportId)
            .HasConstraintName("fk_report_attachments_reports").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UploadedById)
            .HasConstraintName("fk_report_attachments_uploaded_by").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RemovedById)
            .HasConstraintName("fk_report_attachments_removed_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.StorageKey).IsUnique().HasDatabaseName("ux_report_attachments_storage");
        b.HasIndex(x => new { x.ReportId, x.UploadedAtUtc }).IsDescending(false, true).HasDatabaseName("ix_report_attachments_report");
        b.HasIndex(x => new { x.ReportId, x.Sha256 }).IsUnique().HasFilter("removed_at_utc IS NULL")
            .HasDatabaseName("ux_report_attachments_active_hash");
        b.HasIndex(x => x.RemovedAtUtc).HasFilter("removed_at_utc IS NOT NULL AND purged_at_utc IS NULL")
            .HasDatabaseName("ix_report_attachments_purge");
        b.HasIndex(x => x.UploadedAtUtc).HasFilter("scan_status = 'pending'").HasDatabaseName("ix_report_attachments_pending_scan");
        b.HasIndex(x => x.UploadedById).HasDatabaseName("ix_report_attachments_uploaded_by");
        b.HasIndex(x => x.RemovedById).HasDatabaseName("ix_report_attachments_removed_by");
    }
}

internal sealed class ReportSettingsConfiguration : IEntityTypeConfiguration<ReportSettings>
{
    public void Configure(EntityTypeBuilder<ReportSettings> b)
    {
        b.ToTable("report_settings", t =>
        {
            t.HasCheckConstraint("ck_report_settings_singleton", "id = 1");
            t.HasCheckConstraint("ck_report_settings_decision", "decision_days BETWEEN 1 AND 30");
            t.HasCheckConstraint("ck_report_settings_due_soon", "due_soon_days BETWEEN 1 AND 30");
            t.HasCheckConstraint("ck_report_settings_attachments", "max_attachments_per_report BETWEEN 1 AND 100");
        });
        b.HasKey(x => x.Id).HasName("pk_report_settings");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.DecisionDays).HasColumnName("decision_days").HasDefaultValue((short)3).HasSentinel((short)3);
        b.Property(x => x.DueSoonDays).HasColumnName("due_soon_days").HasDefaultValue((short)3).HasSentinel((short)3);
        b.Property(x => x.MaxAttachmentsPerReport).HasColumnName("max_attachments_per_report").HasDefaultValue((short)30).HasSentinel((short)30);
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_report_settings_updated_by").OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => x.UpdatedById).HasDatabaseName("ix_report_settings_updated_by");
    }
}

internal sealed class ReportDeadlineNoticeConfiguration : IEntityTypeConfiguration<ReportDeadlineNotice>
{
    public void Configure(EntityTypeBuilder<ReportDeadlineNotice> b)
    {
        b.ToTable("report_deadline_notices", t => t.HasCheckConstraint("ck_report_deadline_notices_step", "step IN ('due_soon','overdue')"));
        b.HasKey(x => new { x.ReportId, x.Step, x.DueDate }).HasName("pk_report_deadline_notices");
        b.Property(x => x.ReportId).HasColumnName("report_id");
        b.Property(x => x.Step).HasColumnName("step").HasMaxLength(10).IsRequired();
        b.Property(x => x.DueDate).HasColumnName("due_date");
        b.Property(x => x.SentAtUtc).HasColumnName("sent_at_utc");
        b.HasOne<Report>().WithMany().HasForeignKey(x => x.ReportId)
            .HasConstraintName("fk_report_deadline_notices_reports").OnDelete(DeleteBehavior.Cascade);
    }
}
