namespace Infrastructure.Persistence.Configurations;

// Feature 05 tables (04-schema, 09 §7, 11 §4).

internal sealed class WorkItemConfiguration : IEntityTypeConfiguration<WorkItem>
{
    public void Configure(EntityTypeBuilder<WorkItem> b)
    {
        b.ToTable("work_items", t =>
        {
            t.HasCheckConstraint("ck_work_items_priority", "priority IN ('low','medium','high','urgent')");
            t.HasCheckConstraint("ck_work_items_confidentiality", "confidentiality IN ('internal','confidential','restricted')");
            t.HasCheckConstraint("ck_work_items_status",
                "status IN ('open','in_progress','in_review','on_hold','closed','cancelled')");
            t.HasCheckConstraint("ck_work_items_dates", "due_date >= start_date");
            t.HasCheckConstraint("ck_work_items_closed", "(status = 'closed') = (closed_at_utc IS NOT NULL)");
            t.HasCheckConstraint("ck_work_items_archived", "archived_at_utc IS NULL OR status IN ('closed','cancelled')");
            t.HasCheckConstraint("ck_work_items_archived_by", "(archived_at_utc IS NULL) = (archived_by_id IS NULL)");
            t.HasCheckConstraint("ck_work_items_description", "char_length(description) <= 8000");
        });
        b.HasKey(x => x.Id).HasName("pk_work_items");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Reference).HasColumnName("reference").HasMaxLength(20).IsRequired();
        b.Property(x => x.ReferenceYear).HasColumnName("reference_year");
        b.Property(x => x.ReferenceNumber).HasColumnName("reference_number");
        b.Property(x => x.Title).HasColumnName("title").HasMaxLength(WorkItemLimits.TitleMax).IsRequired();
        b.Property(x => x.Description).HasColumnName("description");
        b.Property(x => x.CategoryId).HasColumnName("category_id");
        b.Property(x => x.Priority).HasColumnName("priority").HasMaxLength(10).IsRequired();
        b.Property(x => x.Confidentiality).HasColumnName("confidentiality").HasMaxLength(15).IsRequired();
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(15).IsRequired();
        b.Property(x => x.OwnerId).HasColumnName("owner_id");
        b.Property(x => x.CreatedById).HasColumnName("created_by_id");
        b.Property(x => x.StartDate).HasColumnName("start_date");
        b.Property(x => x.DueDate).HasColumnName("due_date");
        b.Property(x => x.StatusReason).HasColumnName("status_reason").HasMaxLength(WorkItemLimits.ReasonMax);
        b.Property(x => x.Outcome).HasColumnName("outcome").HasMaxLength(WorkItemLimits.OutcomeMax);
        b.Property(x => x.ExceptionReason).HasColumnName("exception_reason").HasMaxLength(WorkItemLimits.ReasonMax);
        b.Property(x => x.ClosedAtUtc).HasColumnName("closed_at_utc");
        b.Property(x => x.ClosedById).HasColumnName("closed_by_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Property(x => x.ArchivedAtUtc).HasColumnName("archived_at_utc");
        b.Property(x => x.ArchivedById).HasColumnName("archived_by_id");
        b.Property(x => x.ArchiveReason).HasColumnName("archive_reason").HasMaxLength(WorkItemLimits.ReasonMax);
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.IsArchived);
        b.Ignore(x => x.CanEdit);
        b.Ignore(x => x.CanClose);

        b.HasMany(x => x.People).WithOne().HasForeignKey(p => p.WorkItemId)
            .HasConstraintName("fk_work_item_people_work_items").OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.People).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_people");

        b.HasOne<LookupItem>().WithMany().HasForeignKey(x => x.CategoryId)
            .HasConstraintName("fk_work_items_category").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.OwnerId)
            .HasConstraintName("fk_work_items_owner").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById)
            .HasConstraintName("fk_work_items_created_by").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ClosedById)
            .HasConstraintName("fk_work_items_closed_by").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ArchivedById)
            .HasConstraintName("fk_work_items_archived_by").OnDelete(DeleteBehavior.Restrict);

        b.HasIndex(x => x.Reference).IsUnique().HasDatabaseName("ux_work_items_reference");
        b.HasIndex(x => new { x.ReferenceYear, x.ReferenceNumber }).IsUnique().HasDatabaseName("ux_work_items_year_number");
        b.HasIndex(x => new { x.Status, x.DueDate }).HasFilter("archived_at_utc IS NULL").HasDatabaseName("ix_work_items_not_archived");
        b.HasIndex(x => x.ArchivedAtUtc).IsDescending().HasFilter("archived_at_utc IS NOT NULL").HasDatabaseName("ix_work_items_archived");
        b.HasIndex(x => new { x.OwnerId, x.Status }).HasDatabaseName("ix_work_items_owner_status");
        b.HasIndex(x => x.CategoryId).HasDatabaseName("ix_work_items_category");
        b.HasIndex(x => x.CreatedById).HasDatabaseName("ix_work_items_created_by");
        b.HasIndex(x => x.ClosedById).HasDatabaseName("ix_work_items_closed_by");
        b.HasIndex(x => x.ArchivedById).HasDatabaseName("ix_work_items_archived_by");
        b.HasIndex(x => x.Confidentiality).HasFilter("confidentiality <> 'internal'").HasDatabaseName("ix_work_items_confidentiality");
        // ix_work_items_title_trgm (GIN pg_trgm) and ix_work_items_reference_prefix (text_pattern_ops) are created in the migration.
    }
}

internal sealed class WorkItemPersonConfiguration : IEntityTypeConfiguration<WorkItemPerson>
{
    public void Configure(EntityTypeBuilder<WorkItemPerson> b)
    {
        b.ToTable("work_item_people", t => t.HasCheckConstraint("ck_work_item_people_role", "role IN ('owner','member','viewer','creator')"));
        b.HasKey(x => new { x.WorkItemId, x.UserId }).HasName("pk_work_item_people");
        b.Property(x => x.WorkItemId).HasColumnName("work_item_id");
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.Role).HasColumnName("role").HasMaxLength(10).IsRequired();
        b.Property(x => x.AddedById).HasColumnName("added_by_id");
        b.Property(x => x.AddedAtUtc).HasColumnName("added_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_work_item_people_users").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AddedById)
            .HasConstraintName("fk_work_item_people_added_by").OnDelete(DeleteBehavior.Restrict);
        // One owner per item: a DEFERRABLE exclusion constraint (migration DeferOwnerUniqueness), checked at commit, so a transfer
        // to someone already on the item can promote them and demote the old owner in one save, in any statement order.
        b.HasIndex(x => new { x.UserId, x.WorkItemId }).HasDatabaseName("ix_work_item_people_user");
        b.HasIndex(x => new { x.WorkItemId, x.Role }).HasDatabaseName("ix_work_item_people_item_role");
        b.HasIndex(x => x.AddedById).HasDatabaseName("ix_work_item_people_added_by");
    }
}

internal sealed class WorkItemActivityConfiguration : IEntityTypeConfiguration<WorkItemActivity>
{
    public void Configure(EntityTypeBuilder<WorkItemActivity> b)
    {
        b.ToTable("work_item_activities");
        b.HasKey(x => x.Id).HasName("pk_work_item_activities");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.WorkItemId).HasColumnName("work_item_id");
        b.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(40).IsRequired();
        b.Property(x => x.ActorId).HasColumnName("actor_id");
        b.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc");
        b.Property(x => x.Data).HasColumnName("data").HasColumnType("jsonb").IsRequired();
        b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId)
            .HasConstraintName("fk_work_item_activities_work_items").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorId)
            .HasConstraintName("fk_work_item_activities_actor").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.WorkItemId, x.OccurredAtUtc, x.Id }).IsDescending(false, true, true)
            .HasDatabaseName("ix_work_item_activities_item");
        b.HasIndex(x => x.ActorId).HasDatabaseName("ix_work_item_activities_actor");
    }
}

internal sealed class WorkItemUpdateConfiguration : IEntityTypeConfiguration<WorkItemUpdate>
{
    public void Configure(EntityTypeBuilder<WorkItemUpdate> b)
    {
        b.ToTable("work_item_updates", t => t.HasCheckConstraint("ck_work_item_updates_kind", "kind IN ('update','obstacle','delay')"));
        b.HasKey(x => x.Id).HasName("pk_work_item_updates");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.WorkItemId).HasColumnName("work_item_id");
        b.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(10).IsRequired();
        b.Property(x => x.Body).HasColumnName("body").HasMaxLength(WorkItemLimits.UpdateMax).IsRequired();
        b.Property(x => x.AuthorId).HasColumnName("author_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId)
            .HasConstraintName("fk_work_item_updates_work_items").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AuthorId)
            .HasConstraintName("fk_work_item_updates_author").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.WorkItemId, x.CreatedAtUtc, x.Id }).IsDescending(false, true, true)
            .HasDatabaseName("ix_work_item_updates_item");
        b.HasIndex(x => x.AuthorId).HasDatabaseName("ix_work_item_updates_author");
    }
}

internal sealed class WorkItemUpdateRequestConfiguration : IEntityTypeConfiguration<WorkItemUpdateRequest>
{
    public void Configure(EntityTypeBuilder<WorkItemUpdateRequest> b)
    {
        b.ToTable("work_item_update_requests", t => t.HasCheckConstraint("ck_work_item_update_requests_close_reason",
            "close_reason IS NULL OR close_reason IN ('answered','reassigned','cancelled')"));
        b.HasKey(x => x.Id).HasName("pk_work_item_update_requests");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.WorkItemId).HasColumnName("work_item_id");
        b.Property(x => x.RequestedById).HasColumnName("requested_by_id");
        b.Property(x => x.RequestedOfId).HasColumnName("requested_of_id");
        b.Property(x => x.Message).HasColumnName("message").HasMaxLength(WorkItemLimits.ReasonMax);
        b.Property(x => x.RequestedAtUtc).HasColumnName("requested_at_utc");
        b.Property(x => x.AnsweredByUpdateId).HasColumnName("answered_by_update_id");
        b.Property(x => x.ClosedAtUtc).HasColumnName("closed_at_utc");
        b.Property(x => x.CloseReason).HasColumnName("close_reason").HasMaxLength(15);
        b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId)
            .HasConstraintName("fk_work_item_update_requests_work_items").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RequestedById)
            .HasConstraintName("fk_work_item_update_requests_requested_by").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RequestedOfId)
            .HasConstraintName("fk_work_item_update_requests_requested_of").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<WorkItemUpdate>().WithMany().HasForeignKey(x => x.AnsweredByUpdateId)
            .HasConstraintName("fk_work_item_update_requests_update").OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => new { x.WorkItemId, x.RequestedById }).IsUnique().HasFilter("closed_at_utc IS NULL")
            .HasDatabaseName("ux_work_item_update_requests_open");
        b.HasIndex(x => x.RequestedById).HasDatabaseName("ix_work_item_update_requests_requested_by");
        b.HasIndex(x => x.RequestedOfId).HasDatabaseName("ix_work_item_update_requests_requested_of");
        b.HasIndex(x => x.AnsweredByUpdateId).HasDatabaseName("ix_work_item_update_requests_update");
    }
}

internal sealed class WorkItemCommentConfiguration : IEntityTypeConfiguration<WorkItemComment>
{
    public void Configure(EntityTypeBuilder<WorkItemComment> b)
    {
        b.ToTable("work_item_comments", t => t.HasCheckConstraint("ck_work_item_comments_body", "(deleted_at_utc IS NULL) = (body IS NOT NULL)"));
        b.HasKey(x => x.Id).HasName("pk_work_item_comments");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.WorkItemId).HasColumnName("work_item_id");
        b.Property(x => x.AuthorId).HasColumnName("author_id");
        b.Property(x => x.Body).HasColumnName("body").HasMaxLength(WorkItemLimits.CommentMax);
        b.PrimitiveCollection(x => x.MentionedUserIds).HasColumnName("mentioned_user_ids").HasDefaultValueSql("'{}'::uuid[]");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.EditedAtUtc).HasColumnName("edited_at_utc");
        b.Property(x => x.DeletedAtUtc).HasColumnName("deleted_at_utc");
        b.Ignore(x => x.IsDeleted);
        b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId)
            .HasConstraintName("fk_work_item_comments_work_items").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AuthorId)
            .HasConstraintName("fk_work_item_comments_author").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.WorkItemId, x.CreatedAtUtc, x.Id }).HasDatabaseName("ix_work_item_comments_item");
        b.HasIndex(x => x.AuthorId).HasDatabaseName("ix_work_item_comments_author");
    }
}

internal sealed class WorkItemClosureRequestConfiguration : IEntityTypeConfiguration<WorkItemClosureRequest>
{
    public void Configure(EntityTypeBuilder<WorkItemClosureRequest> b)
    {
        b.ToTable("work_item_closure_requests", t => t.HasCheckConstraint("ck_work_item_closure_requests_status",
            "status IN ('pending','approved','rejected','withdrawn')"));
        b.HasKey(x => x.Id).HasName("pk_work_item_closure_requests");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.WorkItemId).HasColumnName("work_item_id");
        b.Property(x => x.RequestedById).HasColumnName("requested_by_id");
        b.Property(x => x.ApproverId).HasColumnName("approver_id");
        b.Property(x => x.Outcome).HasColumnName("outcome").HasMaxLength(WorkItemLimits.OutcomeMax).IsRequired();
        b.Property(x => x.ExceptionReason).HasColumnName("exception_reason").HasMaxLength(WorkItemLimits.ReasonMax);
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(10).IsRequired();
        b.Property(x => x.RequestedAtUtc).HasColumnName("requested_at_utc");
        b.Property(x => x.DecidedAtUtc).HasColumnName("decided_at_utc");
        b.Property(x => x.DecidedById).HasColumnName("decided_by_id");
        b.Property(x => x.DecisionNote).HasColumnName("decision_note").HasMaxLength(WorkItemLimits.ReasonMax);
        b.Ignore(x => x.IsPending);
        b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId)
            .HasConstraintName("fk_work_item_closure_requests_work_items").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RequestedById)
            .HasConstraintName("fk_work_item_closure_requests_requested_by").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ApproverId)
            .HasConstraintName("fk_work_item_closure_requests_approver").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.DecidedById)
            .HasConstraintName("fk_work_item_closure_requests_decided_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.WorkItemId).IsUnique().HasFilter("status = 'pending'").HasDatabaseName("ux_work_item_closure_pending");
        b.HasIndex(x => x.ApproverId).HasFilter("status = 'pending'").HasDatabaseName("ix_work_item_closure_approver");
        b.HasIndex(x => x.RequestedById).HasDatabaseName("ix_work_item_closure_requested_by");
        b.HasIndex(x => x.DecidedById).HasDatabaseName("ix_work_item_closure_decided_by");
    }
}

internal sealed class WorkItemSettingsConfiguration : IEntityTypeConfiguration<WorkItemSettings>
{
    public void Configure(EntityTypeBuilder<WorkItemSettings> b)
    {
        b.ToTable("work_item_settings", t =>
        {
            t.HasCheckConstraint("ck_work_item_settings_singleton", "id = 1");
            t.HasCheckConstraint("ck_work_item_settings_closure", "closure_approval IN ('none','one_stage')");
            t.HasCheckConstraint("ck_work_item_settings_due", "default_due_days BETWEEN 1 AND 365");
            t.HasCheckConstraint("ck_work_item_settings_audit", "restricted_view_audit_minutes BETWEEN 0 AND 1440");
            t.HasCheckConstraint("ck_work_item_settings_file", "attachment_max_file_mb BETWEEN 1 AND 100");
            t.HasCheckConstraint("ck_work_item_settings_files", "attachment_max_files_per_upload BETWEEN 1 AND 20");
            t.HasCheckConstraint("ck_work_item_settings_quota", "attachment_item_quota_mb BETWEEN 10 AND 5000");
            t.HasCheckConstraint("ck_work_item_settings_keep", "attachment_keep_removed_days BETWEEN 1 AND 365");
            t.HasCheckConstraint("ck_work_item_settings_delete", "delete_after_archive_days BETWEEN 0 AND 365");
        });
        b.HasKey(x => x.Id).HasName("pk_work_item_settings");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        // Sentinel = the column default: when the row is first inserted, EF sends 0 / false / "none" instead of treating them
        // as "not set" and letting PostgreSQL put the default in (a missing row saved with "delete after 0 days" became 30).
        b.Property(x => x.ClosureApproval).HasColumnName("closure_approval").HasMaxLength(10).HasDefaultValue(ClosureApprovalModes.OneStage).HasSentinel(ClosureApprovalModes.OneStage);
        b.Property(x => x.DefaultDueDays).HasColumnName("default_due_days").HasDefaultValue(30).HasSentinel(30);
        b.Property(x => x.RestrictedViewAuditMinutes).HasColumnName("restricted_view_audit_minutes").HasDefaultValue(10).HasSentinel(10);
        b.Property(x => x.AttachmentsEnabled).HasColumnName("attachments_enabled").HasDefaultValue(true).HasSentinel(true);
        b.Property(x => x.AttachmentMaxFileMb).HasColumnName("attachment_max_file_mb").HasDefaultValue(25).HasSentinel(25);
        b.Property(x => x.AttachmentMaxFilesPerUpload).HasColumnName("attachment_max_files_per_upload").HasDefaultValue(10).HasSentinel(10);
        b.Property(x => x.AttachmentItemQuotaMb).HasColumnName("attachment_item_quota_mb").HasDefaultValue(500).HasSentinel(500);
        b.PrimitiveCollection(x => x.AttachmentDisabledKinds).HasColumnName("attachment_disabled_kinds").HasDefaultValueSql("'{}'::text[]");
        b.Property(x => x.AttachmentKeepRemovedDays).HasColumnName("attachment_keep_removed_days").HasDefaultValue(30).HasSentinel(30);
        b.Property(x => x.DeleteAfterArchiveDays).HasColumnName("delete_after_archive_days").HasDefaultValue(30).HasSentinel(30);
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_work_item_settings_updated_by").OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => x.UpdatedById).HasDatabaseName("ix_work_item_settings_updated_by");
    }
}

internal sealed class WorkItemAttachmentConfiguration : IEntityTypeConfiguration<WorkItemAttachment>
{
    public void Configure(EntityTypeBuilder<WorkItemAttachment> b)
    {
        b.ToTable("work_item_attachments", t =>
        {
            t.HasCheckConstraint("ck_work_item_attachments_kind",
                "kind IN ('pdf','word','excel','powerpoint','markdown','text','csv','image')");
            t.HasCheckConstraint("ck_work_item_attachments_scan", "scan_status IN ('clean','pending','skipped')");
            t.HasCheckConstraint("ck_work_item_attachments_size", "size_bytes > 0");
            t.HasCheckConstraint("ck_work_item_attachments_removed", "(removed_at_utc IS NULL) = (removed_by_id IS NULL)");
        });
        b.HasKey(x => x.Id).HasName("pk_work_item_attachments");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.WorkItemId).HasColumnName("work_item_id");
        b.Property(x => x.OriginalName).HasColumnName("original_name").HasMaxLength(WorkItemLimits.FileNameMax).IsRequired();
        b.Property(x => x.Extension).HasColumnName("extension").HasMaxLength(10).IsRequired();
        b.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(10).IsRequired();
        b.Property(x => x.ContentType).HasColumnName("content_type").HasMaxLength(120).IsRequired();
        b.Property(x => x.SizeBytes).HasColumnName("size_bytes");
        b.Property(x => x.Sha256).HasColumnName("sha256").HasMaxLength(64).IsFixedLength().IsRequired();
        b.Property(x => x.StorageKey).HasColumnName("storage_key").HasMaxLength(80).IsRequired();
        b.Property(x => x.Description).HasColumnName("description").HasMaxLength(WorkItemLimits.AttachmentDescriptionMax);
        b.Property(x => x.ScanStatus).HasColumnName("scan_status").HasMaxLength(10).IsRequired();
        b.Property(x => x.ScanEngine).HasColumnName("scan_engine").HasMaxLength(60);
        b.Property(x => x.ScannedAtUtc).HasColumnName("scanned_at_utc");
        b.Property(x => x.UploadedById).HasColumnName("uploaded_by_id");
        b.Property(x => x.UploadedAtUtc).HasColumnName("uploaded_at_utc");
        b.Property(x => x.RemovedAtUtc).HasColumnName("removed_at_utc");
        b.Property(x => x.RemovedById).HasColumnName("removed_by_id");
        b.Property(x => x.RemovalReason).HasColumnName("removal_reason").HasMaxLength(WorkItemLimits.ReasonMax);
        b.Property(x => x.PurgedAtUtc).HasColumnName("purged_at_utc");
        b.Ignore(x => x.IsRemoved);
        b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId)
            .HasConstraintName("fk_work_item_attachments_work_items").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UploadedById)
            .HasConstraintName("fk_work_item_attachments_uploaded_by").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RemovedById)
            .HasConstraintName("fk_work_item_attachments_removed_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.StorageKey).IsUnique().HasDatabaseName("ux_work_item_attachments_storage");
        b.HasIndex(x => new { x.WorkItemId, x.UploadedAtUtc }).IsDescending(false, true).HasFilter("removed_at_utc IS NULL")
            .HasDatabaseName("ix_work_item_attachments_item");
        b.HasIndex(x => new { x.WorkItemId, x.Sha256 }).IsUnique().HasFilter("removed_at_utc IS NULL")
            .HasDatabaseName("ux_work_item_attachments_item_hash");
        b.HasIndex(x => x.RemovedAtUtc).HasFilter("removed_at_utc IS NOT NULL AND purged_at_utc IS NULL")
            .HasDatabaseName("ix_work_item_attachments_purge");
        b.HasIndex(x => x.UploadedAtUtc).HasFilter("scan_status = 'pending'").HasDatabaseName("ix_work_item_attachments_pending_scan");
        b.HasIndex(x => x.UploadedById).HasDatabaseName("ix_work_item_attachments_uploaded_by");
        b.HasIndex(x => x.RemovedById).HasDatabaseName("ix_work_item_attachments_removed_by");
    }
}

internal sealed class DeletedRecordConfiguration : IEntityTypeConfiguration<DeletedRecord>
{
    public void Configure(EntityTypeBuilder<DeletedRecord> b)
    {
        b.ToTable("deleted_records");
        b.HasKey(x => x.Id).HasName("pk_deleted_records");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.RecordKind).HasColumnName("record_kind").HasMaxLength(30).IsRequired();
        b.Property(x => x.RecordId).HasColumnName("record_id");
        b.Property(x => x.Reference).HasColumnName("reference").HasMaxLength(30).IsRequired();
        b.Property(x => x.Title).HasColumnName("title").HasMaxLength(WorkItemLimits.TitleMax);
        b.Property(x => x.Confidentiality).HasColumnName("confidentiality").HasMaxLength(15).IsRequired();
        b.Property(x => x.CategoryCode).HasColumnName("category_code").HasMaxLength(50);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.CreatedById).HasColumnName("created_by_id");
        b.Property(x => x.ArchivedAtUtc).HasColumnName("archived_at_utc");
        b.Property(x => x.ArchivedById).HasColumnName("archived_by_id");
        b.Property(x => x.ArchiveReason).HasColumnName("archive_reason").HasMaxLength(WorkItemLimits.ReasonMax).IsRequired();
        b.Property(x => x.DeletedAtUtc).HasColumnName("deleted_at_utc");
        b.Property(x => x.DeletedById).HasColumnName("deleted_by_id");
        b.Property(x => x.DeleteReason).HasColumnName("delete_reason").HasMaxLength(WorkItemLimits.ReasonMax).IsRequired();
        b.Property(x => x.Summary).HasColumnName("summary").HasColumnType("jsonb").IsRequired();
        b.Property(x => x.FilesPurgedAtUtc).HasColumnName("files_purged_at_utc");
        b.Property(x => x.KpiHistory).HasColumnName("kpi_history").HasMaxLength(10);
        b.Property(x => x.KpiFactsRemoved).HasColumnName("kpi_facts_removed");
        b.ToTable(t => t.HasCheckConstraint("ck_deleted_records_kpi_history", "kpi_history IS NULL OR kpi_history IN ('keep','remove')"));
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById)
            .HasConstraintName("fk_deleted_records_created_by").OnDelete(DeleteBehavior.SetNull);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ArchivedById)
            .HasConstraintName("fk_deleted_records_archived_by").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.DeletedById)
            .HasConstraintName("fk_deleted_records_deleted_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.RecordKind, x.RecordId }).IsUnique().HasDatabaseName("ux_deleted_records_kind_id");
        b.HasIndex(x => x.DeletedAtUtc).IsDescending().HasDatabaseName("ix_deleted_records_deleted");
        b.HasIndex(x => x.DeletedAtUtc).HasFilter("files_purged_at_utc IS NULL").HasDatabaseName("ix_deleted_records_files_pending");
        b.HasIndex(x => x.CreatedById).HasDatabaseName("ix_deleted_records_created_by");
        b.HasIndex(x => x.ArchivedById).HasDatabaseName("ix_deleted_records_archived_by");
        b.HasIndex(x => x.DeletedById).HasDatabaseName("ix_deleted_records_deleted_by");
    }
}
