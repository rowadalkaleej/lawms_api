namespace Infrastructure.Persistence.Configurations;

// Feature 11 tables (04-schema §2). Every foreign key has an index (same rule as Features 03–10).
// document_counters, the file lock and the legal hold triggers are created in the migration (raw SQL).

internal sealed class DocumentConfiguration : IEntityTypeConfiguration<Document>
{
    public void Configure(EntityTypeBuilder<Document> b)
    {
        b.ToTable("documents", t =>
        {
            t.HasCheckConstraint("ck_documents_last_version", "last_version BETWEEN 1 AND 50");
            t.HasCheckConstraint("ck_documents_confidentiality", "confidentiality IN ('internal','restricted')");
            t.HasCheckConstraint("ck_documents_audience_value", "audience IN ('record','named')");
            t.HasCheckConstraint("ck_documents_one_link", "num_nonnulls(task_id, report_id, correspondence_id) <= 1");
            t.HasCheckConstraint("ck_documents_current", "current_version BETWEEN 1 AND last_version");
            // "Named people only" exists only on a restricted document, and is the only choice without a link
            t.HasCheckConstraint("ck_documents_audience", "audience = 'record' OR confidentiality = 'restricted'");
            t.HasCheckConstraint("ck_documents_unlinked",
                "confidentiality = 'internal' OR audience = 'named' OR num_nonnulls(work_item_id, task_id, report_id, correspondence_id) > 0");
            t.HasCheckConstraint("ck_documents_hold", "num_nonnulls(legal_hold_at_utc, legal_hold_by_id, legal_hold_reason) IN (0, 3)");
            t.HasCheckConstraint("ck_documents_archive", "num_nonnulls(archived_at_utc, archived_by_id, archive_reason) IN (0, 3)");
        });
        b.HasKey(x => x.Id).HasName("pk_documents");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Reference).HasColumnName("reference").HasMaxLength(24).IsRequired();
        b.Property(x => x.ReferenceYear).HasColumnName("reference_year");
        b.Property(x => x.ReferenceNumber).HasColumnName("reference_number");
        b.Property(x => x.Title).HasColumnName("title").HasMaxLength(DocumentLimits.TitleMax).IsRequired();
        b.Property(x => x.CategoryId).HasColumnName("category_id");
        b.Property(x => x.Description).HasColumnName("description").HasMaxLength(DocumentLimits.DescriptionMax);
        // Sentinels = column defaults (F05 lesson): a null current version is sent, not defaulted.
        b.Property(x => x.LastVersion).HasColumnName("last_version").HasDefaultValue(1).HasSentinel(1);
        b.Property(x => x.CurrentVersion).HasColumnName("current_version").HasDefaultValue(1).HasSentinel(1);
        b.Property(x => x.Confidentiality).HasColumnName("confidentiality").HasMaxLength(15).IsRequired();
        b.Property(x => x.Audience).HasColumnName("audience").HasMaxLength(10).IsRequired()
            .HasDefaultValue(DocumentAudiences.Record).HasSentinel(DocumentAudiences.Record);
        b.Property(x => x.WorkItemId).HasColumnName("work_item_id");
        b.Property(x => x.TaskId).HasColumnName("task_id");
        b.Property(x => x.ReportId).HasColumnName("report_id");
        b.Property(x => x.CorrespondenceId).HasColumnName("correspondence_id");
        b.Property(x => x.LegalHoldAtUtc).HasColumnName("legal_hold_at_utc");
        b.Property(x => x.LegalHoldById).HasColumnName("legal_hold_by_id");
        b.Property(x => x.LegalHoldReason).HasColumnName("legal_hold_reason").HasMaxLength(DocumentLimits.ReasonMax);
        b.Property(x => x.CreatedById).HasColumnName("created_by_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Property(x => x.ArchivedAtUtc).HasColumnName("archived_at_utc");
        b.Property(x => x.ArchivedById).HasColumnName("archived_by_id");
        b.Property(x => x.ArchiveReason).HasColumnName("archive_reason").HasMaxLength(DocumentLimits.ReasonMax);
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.IsArchived);
        b.Ignore(x => x.IsOnHold);
        b.Ignore(x => x.Link);

        b.HasMany(x => x.People).WithOne().HasForeignKey(p => p.DocumentId)
            .HasConstraintName("fk_document_people_documents").OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.People).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_people");

        b.HasOne<LookupItem>().WithMany().HasForeignKey(x => x.CategoryId)
            .HasConstraintName("fk_documents_category").OnDelete(DeleteBehavior.Restrict);
        // RESTRICT (A4): a document never disappears as a side effect; the delete code removes it first, and a held one stops everything
        b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId)
            .HasConstraintName("fk_documents_work_items").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.TaskId)
            .HasConstraintName("fk_documents_tasks").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Report>().WithMany().HasForeignKey(x => x.ReportId)
            .HasConstraintName("fk_documents_reports").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Letter>().WithMany().HasForeignKey(x => x.CorrespondenceId)
            .HasConstraintName("fk_documents_correspondence").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.LegalHoldById)
            .HasConstraintName("fk_documents_legal_hold_by").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById)
            .HasConstraintName("fk_documents_created_by").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ArchivedById)
            .HasConstraintName("fk_documents_archived_by").OnDelete(DeleteBehavior.Restrict);

        b.HasIndex(x => x.Reference).IsUnique().HasDatabaseName("ux_documents_reference");
        b.HasIndex(x => new { x.ReferenceYear, x.ReferenceNumber }).IsUnique().HasDatabaseName("ux_documents_number");
        b.HasIndex(x => new { x.UpdatedAtUtc, x.Id }).IsDescending(true, true).HasFilter("archived_at_utc IS NULL").HasDatabaseName("ix_documents_list");
        b.HasIndex(x => x.CategoryId).HasDatabaseName("ix_documents_category");
        b.HasIndex(x => new { x.CreatedById, x.UpdatedAtUtc }).IsDescending(false, true).HasDatabaseName("ix_documents_creator");
        b.HasIndex(x => x.LegalHoldAtUtc).HasFilter("legal_hold_at_utc IS NOT NULL").HasDatabaseName("ix_documents_hold");
        b.HasIndex(x => x.WorkItemId).HasFilter("work_item_id IS NOT NULL").HasDatabaseName("ix_documents_item");
        b.HasIndex(x => x.TaskId).HasFilter("task_id IS NOT NULL").HasDatabaseName("ix_documents_task");
        b.HasIndex(x => x.ReportId).HasFilter("report_id IS NOT NULL").HasDatabaseName("ix_documents_report");
        b.HasIndex(x => x.CorrespondenceId).HasFilter("correspondence_id IS NOT NULL").HasDatabaseName("ix_documents_letter");
        b.HasIndex(x => x.LegalHoldById).HasFilter("legal_hold_by_id IS NOT NULL").HasDatabaseName("ix_documents_legal_hold_by");
        b.HasIndex(x => x.ArchivedById).HasFilter("archived_by_id IS NOT NULL").HasDatabaseName("ix_documents_archived_by");
    }
}

internal sealed class DocumentPersonConfiguration : IEntityTypeConfiguration<DocumentPerson>
{
    public void Configure(EntityTypeBuilder<DocumentPerson> b)
    {
        b.ToTable("document_people");
        b.HasKey(x => new { x.DocumentId, x.UserId }).HasName("pk_document_people");
        b.Property(x => x.DocumentId).HasColumnName("document_id");
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.AddedById).HasColumnName("added_by_id");
        b.Property(x => x.AddedAtUtc).HasColumnName("added_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_document_people_user").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AddedById)
            .HasConstraintName("fk_document_people_added_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.UserId, x.DocumentId }).HasDatabaseName("ix_document_people_user");
        b.HasIndex(x => x.AddedById).HasDatabaseName("ix_document_people_added_by");
    }
}

internal sealed class DocumentVersionConfiguration : IEntityTypeConfiguration<DocumentVersion>
{
    public void Configure(EntityTypeBuilder<DocumentVersion> b)
    {
        b.ToTable("document_versions", t =>
        {
            t.HasCheckConstraint("ck_document_versions_number", "number BETWEEN 1 AND 50");
            t.HasCheckConstraint("ck_document_versions_kind", "kind IN ('pdf','word','excel','powerpoint','markdown','text','csv','image')");
            t.HasCheckConstraint("ck_document_versions_size", "size_bytes > 0");
            t.HasCheckConstraint("ck_document_versions_scan", "scan_status IN ('clean','pending','skipped')");
            t.HasCheckConstraint("ck_document_versions_withdrawn", "num_nonnulls(withdrawn_at_utc, withdrawn_by_id, withdraw_reason) IN (0, 3)");
            t.HasCheckConstraint("ck_document_versions_withdrawn_approved", "withdrawn_at_utc IS NULL OR approved_at_utc IS NULL");
            t.HasCheckConstraint("ck_document_versions_approved", "(approved_at_utc IS NULL) = (approved_by_id IS NULL)");
            // DR9: nobody approves their own upload, except the department manager ("approved by default")
            t.HasCheckConstraint("ck_document_versions_not_own", "approved_by_id IS NULL OR approved_by_id <> uploaded_by_id OR approved_by_default");
            t.HasCheckConstraint("ck_document_versions_default",
                "NOT approved_by_default OR (approved_by_id IS NOT NULL AND approved_by_id = uploaded_by_id)");
        });
        b.HasKey(x => x.Id).HasName("pk_document_versions");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.DocumentId).HasColumnName("document_id");
        b.Property(x => x.Number).HasColumnName("number");
        b.Property(x => x.OriginalName).HasColumnName("original_name").HasMaxLength(WorkItemLimits.FileNameMax).IsRequired();
        b.Property(x => x.Extension).HasColumnName("extension").HasMaxLength(10).IsRequired();
        b.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(10).IsRequired();
        b.Property(x => x.ContentType).HasColumnName("content_type").HasMaxLength(120).IsRequired();
        b.Property(x => x.SizeBytes).HasColumnName("size_bytes");
        b.Property(x => x.Sha256).HasColumnName("sha256").HasMaxLength(64).IsFixedLength().IsRequired();
        b.Property(x => x.StorageKey).HasColumnName("storage_key").HasMaxLength(100).IsRequired();
        b.Property(x => x.Note).HasColumnName("note").HasMaxLength(DocumentLimits.NoteMax);
        b.Property(x => x.ScanStatus).HasColumnName("scan_status").HasMaxLength(10).IsRequired();
        b.Property(x => x.ScanEngine).HasColumnName("scan_engine").HasMaxLength(60);
        b.Property(x => x.ScannedAtUtc).HasColumnName("scanned_at_utc");
        b.Property(x => x.UploadedById).HasColumnName("uploaded_by_id");
        b.Property(x => x.UploadedAtUtc).HasColumnName("uploaded_at_utc");
        b.Property(x => x.ApprovedAtUtc).HasColumnName("approved_at_utc");
        b.Property(x => x.ApprovedById).HasColumnName("approved_by_id");
        b.Property(x => x.ApprovedByDefault).HasColumnName("approved_by_default").HasDefaultValue(false);
        b.Property(x => x.PurgedAtUtc).HasColumnName("purged_at_utc");
        b.Property(x => x.WithdrawnAtUtc).HasColumnName("withdrawn_at_utc");
        b.Property(x => x.WithdrawnById).HasColumnName("withdrawn_by_id");
        b.Property(x => x.WithdrawReason).HasColumnName("withdraw_reason").HasMaxLength(DocumentLimits.ReasonMax);
        b.Ignore(x => x.IsApproved);
        b.Ignore(x => x.IsWithdrawn);

        b.HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId)
            .HasConstraintName("fk_document_versions_documents").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UploadedById)
            .HasConstraintName("fk_document_versions_uploaded_by").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ApprovedById)
            .HasConstraintName("fk_document_versions_approved_by").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.WithdrawnById)
            .HasConstraintName("fk_document_versions_withdrawn_by").OnDelete(DeleteBehavior.Restrict);

        b.HasIndex(x => new { x.DocumentId, x.Number }).IsUnique().HasDatabaseName("ux_document_versions_number");
        b.HasIndex(x => x.StorageKey).IsUnique().HasDatabaseName("ux_document_versions_storage");
        b.HasIndex(x => x.UploadedAtUtc).HasFilter("scan_status = 'pending' AND purged_at_utc IS NULL").HasDatabaseName("ix_document_versions_pending_scan");
        b.HasIndex(x => x.UploadedById).HasDatabaseName("ix_document_versions_uploaded_by");
        b.HasIndex(x => x.ApprovedById).HasFilter("approved_by_id IS NOT NULL").HasDatabaseName("ix_document_versions_approved_by");
        b.HasIndex(x => x.WithdrawnById).HasFilter("withdrawn_by_id IS NOT NULL").HasDatabaseName("ix_document_versions_withdrawn_by");
    }
}

internal sealed class DocumentActivityConfiguration : IEntityTypeConfiguration<DocumentActivity>
{
    public void Configure(EntityTypeBuilder<DocumentActivity> b)
    {
        b.ToTable("document_activities");
        b.HasKey(x => x.Id).HasName("pk_document_activities");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.DocumentId).HasColumnName("document_id");
        b.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(40).IsRequired();
        b.Property(x => x.ActorId).HasColumnName("actor_id");
        b.Property(x => x.Data).HasColumnName("data").HasColumnType("jsonb").IsRequired().HasDefaultValue("{}").HasSentinel("{}");
        b.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc");
        b.HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId)
            .HasConstraintName("fk_document_activities_documents").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorId)
            .HasConstraintName("fk_document_activities_actor").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.DocumentId, x.OccurredAtUtc }).IsDescending(false, true).HasDatabaseName("ix_document_activities");
        b.HasIndex(x => x.ActorId).HasDatabaseName("ix_document_activities_actor");
    }
}
