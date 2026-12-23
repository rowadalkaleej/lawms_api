namespace Infrastructure.Persistence.Configurations;

internal sealed class LetterConfiguration : IEntityTypeConfiguration<Letter>
{
    public void Configure(EntityTypeBuilder<Letter> b)
    {
        b.ToTable("correspondence", t =>
        {
            t.HasCheckConstraint("ck_correspondence_type_direction",
                "(type = 'incoming' AND direction = 'received') OR (type = 'outgoing' AND direction = 'sent') OR (type = 'internal' AND direction IN ('received','sent'))");
            t.HasCheckConstraint("ck_correspondence_status",
                "(direction = 'received' AND status IN ('registered','in_progress','responded','closed','cancelled')) OR (direction = 'sent' AND status IN ('draft','in_approval','approved','sent','cancelled'))");
            t.HasCheckConstraint("ck_correspondence_reply",
                "(NOT reply_required AND reply_due_date IS NULL) OR (reply_required AND direction = 'received' AND reply_due_date IS NOT NULL)");
            t.HasCheckConstraint("ck_correspondence_approver", "status <> 'in_approval' OR (approver_id IS NOT NULL AND submitted_by_id IS NOT NULL)");
            t.HasCheckConstraint("ck_correspondence_not_self_approved",
                "status <> 'in_approval' OR approver_id NOT IN (created_by_id, responsible_id, submitted_by_id)");
            t.HasCheckConstraint("ck_correspondence_outgoing_approved", "NOT (type = 'outgoing' AND status IN ('approved','sent')) OR approved_at_utc IS NOT NULL");
            t.HasCheckConstraint("ck_correspondence_self", "reply_to_id IS NULL OR reply_to_id <> id");
            t.HasCheckConstraint("ck_correspondence_sent", "(status = 'sent') = (sent_on IS NOT NULL)");
        });
        b.HasKey(x => x.Id).HasName("pk_correspondence");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Reference).HasColumnName("reference").HasMaxLength(24).IsRequired();
        b.Property(x => x.ReferenceYear).HasColumnName("reference_year");
        b.Property(x => x.ReferenceNumber).HasColumnName("reference_number");
        b.Property(x => x.Type).HasColumnName("type").HasMaxLength(10).IsRequired();
        b.Property(x => x.Direction).HasColumnName("direction").HasMaxLength(10).IsRequired();
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(12).IsRequired();
        b.Property(x => x.Subject).HasColumnName("subject").HasMaxLength(CorrespondenceLimits.SubjectMax).IsRequired();
        b.Property(x => x.Party).HasColumnName("party").HasMaxLength(CorrespondenceLimits.PartyMax).IsRequired();
        b.Property(x => x.PartyReference).HasColumnName("party_reference").HasMaxLength(CorrespondenceLimits.PartyReferenceMax);
        b.Property(x => x.LetterDate).HasColumnName("letter_date");
        b.Property(x => x.Summary).HasColumnName("summary").HasMaxLength(CorrespondenceLimits.SummaryMax);
        b.Property(x => x.ResponsibleId).HasColumnName("responsible_id");
        b.Property(x => x.WorkItemId).HasColumnName("work_item_id");
        b.Property(x => x.TaskId).HasColumnName("task_id");
        b.Property(x => x.ReplyToId).HasColumnName("reply_to_id");
        b.Property(x => x.ReplyRequired).HasColumnName("reply_required");
        b.Property(x => x.ReplyDueDate).HasColumnName("reply_due_date");
        b.Property(x => x.AnsweredAtUtc).HasColumnName("answered_at_utc");
        b.Property(x => x.ApproverId).HasColumnName("approver_id");
        b.Property(x => x.SubmittedById).HasColumnName("submitted_by_id");
        b.Property(x => x.SubmittedAtUtc).HasColumnName("submitted_at_utc");
        b.Property(x => x.ApprovedAtUtc).HasColumnName("approved_at_utc");
        b.Property(x => x.SentOn).HasColumnName("sent_on");
        b.Property(x => x.StatusReason).HasColumnName("status_reason").HasMaxLength(CorrespondenceLimits.ReasonMax);
        b.Property(x => x.ClosedAtUtc).HasColumnName("closed_at_utc");
        b.Property(x => x.CreatedById).HasColumnName("created_by_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Property(x => x.ArchivedAtUtc).HasColumnName("archived_at_utc");
        b.Property(x => x.ArchivedById).HasColumnName("archived_by_id");
        b.Property(x => x.ArchiveReason).HasColumnName("archive_reason").HasMaxLength(CorrespondenceLimits.ReasonMax);
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.IsArchived);
        b.Ignore(x => x.IsReceived);
        b.Ignore(x => x.IsOpen);
        b.Ignore(x => x.AwaitsReply);

        b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId)
            .HasConstraintName("fk_correspondence_work_items").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.TaskId)
            .HasConstraintName("fk_correspondence_tasks").OnDelete(DeleteBehavior.SetNull);
        b.HasOne<Letter>().WithMany().HasForeignKey(x => x.ReplyToId)
            .HasConstraintName("fk_correspondence_reply_to").OnDelete(DeleteBehavior.SetNull);
        foreach (var (prop, name) in new (System.Linq.Expressions.Expression<Func<Letter, object?>>, string)[]
                 {
                     (x => x.ResponsibleId, "responsible"), (x => x.CreatedById, "created_by"), (x => x.ApproverId, "approver"),
                     (x => x.SubmittedById, "submitted_by"), (x => x.ArchivedById, "archived_by"),
                 })
            b.HasOne<ApplicationUser>().WithMany().HasForeignKey(prop).HasConstraintName($"fk_correspondence_{name}").OnDelete(DeleteBehavior.Restrict);

        b.HasIndex(x => x.Reference).IsUnique().HasDatabaseName("ux_correspondence_reference");
        b.HasIndex(x => new { x.ReferenceYear, x.ReferenceNumber }).IsUnique().HasDatabaseName("ux_correspondence_number");
        b.HasIndex(x => new { x.ResponsibleId, x.Status }).HasFilter("archived_at_utc IS NULL").HasDatabaseName("ix_correspondence_responsible");
        b.HasIndex(x => new { x.LetterDate, x.Id }).IsDescending(true, true).HasFilter("archived_at_utc IS NULL").HasDatabaseName("ix_correspondence_list");
        b.HasIndex(x => x.ReplyDueDate)
            .HasFilter("reply_required AND answered_at_utc IS NULL AND status IN ('registered','in_progress') AND archived_at_utc IS NULL")
            .HasDatabaseName("ix_correspondence_reply_due");
        b.HasIndex(x => x.WorkItemId).HasFilter("work_item_id IS NOT NULL").HasDatabaseName("ix_correspondence_item");
        b.HasIndex(x => x.TaskId).HasFilter("task_id IS NOT NULL").HasDatabaseName("ix_correspondence_task");
        b.HasIndex(x => x.ReplyToId).HasFilter("reply_to_id IS NOT NULL").HasDatabaseName("ix_correspondence_reply_to");
        b.HasIndex(x => x.CreatedById).HasDatabaseName("ix_correspondence_created_by");
        b.HasIndex(x => x.ApproverId).HasFilter("approver_id IS NOT NULL").HasDatabaseName("ix_correspondence_approver");
        b.HasIndex(x => x.SubmittedById).HasFilter("submitted_by_id IS NOT NULL").HasDatabaseName("ix_correspondence_submitted_by");
        b.HasIndex(x => x.ArchivedById).HasFilter("archived_by_id IS NOT NULL").HasDatabaseName("ix_correspondence_archived_by");
    }
}

internal sealed class LetterActivityConfiguration : IEntityTypeConfiguration<LetterActivity>
{
    public void Configure(EntityTypeBuilder<LetterActivity> b)
    {
        b.ToTable("correspondence_activities");
        b.HasKey(x => x.Id).HasName("pk_correspondence_activities");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.LetterId).HasColumnName("correspondence_id");
        b.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(40).IsRequired();
        b.Property(x => x.ActorId).HasColumnName("actor_id");
        b.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc");
        b.Property(x => x.Data).HasColumnName("data").HasColumnType("jsonb").IsRequired();
        b.HasOne<Letter>().WithMany().HasForeignKey(x => x.LetterId)
            .HasConstraintName("fk_correspondence_activities_correspondence").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorId)
            .HasConstraintName("fk_correspondence_activities_actor").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.LetterId, x.OccurredAtUtc, x.Id }).IsDescending(false, true, true).HasDatabaseName("ix_correspondence_activities_report");
        b.HasIndex(x => x.ActorId).HasDatabaseName("ix_correspondence_activities_actor");
    }
}

internal sealed class LetterAttachmentConfiguration : IEntityTypeConfiguration<LetterAttachment>
{
    public void Configure(EntityTypeBuilder<LetterAttachment> b)
    {
        b.ToTable("correspondence_attachments", t =>
        {
            t.HasCheckConstraint("ck_correspondence_attachments_kind", "kind IN ('pdf','word','excel','powerpoint','markdown','text','csv','image')");
            t.HasCheckConstraint("ck_correspondence_attachments_scan", "scan_status IN ('clean','pending','skipped')");
            t.HasCheckConstraint("ck_correspondence_attachments_size", "size_bytes > 0");
            t.HasCheckConstraint("ck_correspondence_attachments_removed", "(removed_at_utc IS NULL) = (removed_by_id IS NULL)");
        });
        b.HasKey(x => x.Id).HasName("pk_correspondence_attachments");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.LetterId).HasColumnName("correspondence_id");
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
        b.Property(x => x.RemovalReason).HasColumnName("removal_reason").HasMaxLength(CorrespondenceLimits.ReasonMax);
        b.Property(x => x.PurgedAtUtc).HasColumnName("purged_at_utc");
        b.Ignore(x => x.IsRemoved);
        b.HasOne<Letter>().WithMany().HasForeignKey(x => x.LetterId)
            .HasConstraintName("fk_correspondence_attachments_correspondence").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UploadedById)
            .HasConstraintName("fk_correspondence_attachments_uploaded_by").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RemovedById)
            .HasConstraintName("fk_correspondence_attachments_removed_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.StorageKey).IsUnique().HasDatabaseName("ux_correspondence_attachments_storage");
        b.HasIndex(x => new { x.LetterId, x.UploadedAtUtc }).IsDescending(false, true).HasDatabaseName("ix_correspondence_attachments_report");
        b.HasIndex(x => new { x.LetterId, x.Sha256 }).IsUnique().HasFilter("removed_at_utc IS NULL")
            .HasDatabaseName("ux_correspondence_attachments_active_hash");
        b.HasIndex(x => x.RemovedAtUtc).HasFilter("removed_at_utc IS NOT NULL AND purged_at_utc IS NULL")
            .HasDatabaseName("ix_correspondence_attachments_purge");
        b.HasIndex(x => x.UploadedAtUtc).HasFilter("scan_status = 'pending'").HasDatabaseName("ix_correspondence_attachments_pending_scan");
        b.HasIndex(x => x.UploadedById).HasDatabaseName("ix_correspondence_attachments_uploaded_by");
        b.HasIndex(x => x.RemovedById).HasDatabaseName("ix_correspondence_attachments_removed_by");
    }
}

internal sealed class LetterDeadlineNoticeConfiguration : IEntityTypeConfiguration<LetterDeadlineNotice>
{
    public void Configure(EntityTypeBuilder<LetterDeadlineNotice> b)
    {
        b.ToTable("correspondence_deadline_notices", t => t.HasCheckConstraint("ck_correspondence_deadline_notices_step", "step IN ('due_soon','overdue')"));
        b.HasKey(x => new { x.LetterId, x.Step, x.DueDate }).HasName("pk_correspondence_deadline_notices");
        b.Property(x => x.LetterId).HasColumnName("correspondence_id");
        b.Property(x => x.Step).HasColumnName("step").HasMaxLength(10).IsRequired();
        b.Property(x => x.DueDate).HasColumnName("due_date");
        b.Property(x => x.SentAtUtc).HasColumnName("sent_at_utc");
        b.HasOne<Letter>().WithMany().HasForeignKey(x => x.LetterId)
            .HasConstraintName("fk_correspondence_deadline_notices_correspondence").OnDelete(DeleteBehavior.Cascade);
    }
}
