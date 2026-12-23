namespace Infrastructure.Persistence.Configurations;

// Feature 06 tables (04-schema §2, 09 §5, 10 §2). Every foreign key has an index (same rule as Features 03–05).

internal sealed class WorkTaskConfiguration : IEntityTypeConfiguration<WorkTask>
{
    public void Configure(EntityTypeBuilder<WorkTask> b)
    {
        b.ToTable("tasks", t =>
        {
            t.HasCheckConstraint("ck_tasks_priority", "priority IN ('low','medium','high','urgent')");
            t.HasCheckConstraint("ck_tasks_complexity", "complexity IN ('simple','moderate','complex')");
            t.HasCheckConstraint("ck_tasks_status", "status IN ('scheduled','todo','in_progress','in_review','done','on_hold','cancelled')");
            t.HasCheckConstraint("ck_tasks_scheduled", "status <> 'scheduled' OR (release_at_utc IS NOT NULL AND released_at_utc IS NULL)");
            t.HasCheckConstraint("ck_tasks_dates", "due_date IS NULL OR due_date >= start_date");
            t.HasCheckConstraint("ck_tasks_done", "(status = 'done') = (completed_at_utc IS NOT NULL)");
            t.HasCheckConstraint("ck_tasks_reviewer", "reviewer_id IS NULL OR reviewer_id IS DISTINCT FROM assignee_id");
            t.HasCheckConstraint("ck_tasks_archived", "archived_at_utc IS NULL OR (work_item_id IS NULL AND status IN ('done','cancelled'))");
            t.HasCheckConstraint("ck_tasks_archived_by", "(archived_at_utc IS NULL) = (archived_by_id IS NULL)");
            t.HasCheckConstraint("ck_tasks_description", "char_length(description) <= 8000");
            t.HasCheckConstraint("ck_tasks_estimated", "estimated_hours BETWEEN 0 AND 999.5");
            t.HasCheckConstraint("ck_tasks_actual", "actual_hours BETWEEN 0 AND 999.5");
        });
        b.HasKey(x => x.Id).HasName("pk_tasks");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Reference).HasColumnName("reference").HasMaxLength(20).IsRequired();
        b.Property(x => x.ReferenceYear).HasColumnName("reference_year");
        b.Property(x => x.ReferenceNumber).HasColumnName("reference_number");
        b.Property(x => x.WorkItemId).HasColumnName("work_item_id");
        b.Property(x => x.ParentId).HasColumnName("parent_id");
        b.Property(x => x.SeriesId).HasColumnName("series_id");
        b.Property(x => x.SourceReportId).HasColumnName("source_report_id");
        b.Property(x => x.SourceRecommendationId).HasColumnName("source_recommendation_id");
        b.Property(x => x.SourceCorrespondenceId).HasColumnName("source_correspondence_id");
        b.Property(x => x.Title).HasColumnName("title").HasMaxLength(TaskLimits.TitleMax).IsRequired();
        b.Property(x => x.Description).HasColumnName("description");
        b.Property(x => x.TypeId).HasColumnName("type_id");
        b.Property(x => x.Priority).HasColumnName("priority").HasMaxLength(10).IsRequired();
        b.Property(x => x.Complexity).HasColumnName("complexity").HasMaxLength(10).IsRequired();
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(15).IsRequired();
        b.Property(x => x.ReleaseAtUtc).HasColumnName("release_at_utc");
        b.Property(x => x.ReleasedAtUtc).HasColumnName("released_at_utc");
        b.Property(x => x.AssigneeId).HasColumnName("assignee_id");
        b.Property(x => x.AssignedById).HasColumnName("assigned_by_id");
        b.Property(x => x.RequiresReview).HasColumnName("requires_review");
        b.Property(x => x.ReviewerId).HasColumnName("reviewer_id");
        b.Property(x => x.ReviewedById).HasColumnName("reviewed_by_id");
        b.Property(x => x.ReworkCount).HasColumnName("rework_count");
        b.Property(x => x.StartDate).HasColumnName("start_date");
        b.Property(x => x.DueDate).HasColumnName("due_date");
        b.Property(x => x.OriginalDueDate).HasColumnName("original_due_date");
        b.Property(x => x.EstimatedHours).HasColumnName("estimated_hours").HasPrecision(5, 1);
        b.Property(x => x.ActualHours).HasColumnName("actual_hours").HasPrecision(5, 1);
        b.Property(x => x.StatusReason).HasColumnName("status_reason").HasMaxLength(TaskLimits.ReasonMax);
        b.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc");
        b.Property(x => x.CreatedById).HasColumnName("created_by_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Property(x => x.ArchivedAtUtc).HasColumnName("archived_at_utc");
        b.Property(x => x.ArchivedById).HasColumnName("archived_by_id");
        b.Property(x => x.ArchiveReason).HasColumnName("archive_reason").HasMaxLength(TaskLimits.ReasonMax);
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.IsArchived);
        b.Ignore(x => x.IsStandalone);
        b.Ignore(x => x.IsSubtask);
        b.Ignore(x => x.IsScheduled);
        b.Ignore(x => x.IsOpen);
        b.Ignore(x => x.ChecklistComplete);

        b.HasMany(x => x.Checklist).WithOne().HasForeignKey(c => c.TaskId)
            .HasConstraintName("fk_task_checklist_items_tasks").OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Checklist).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_checklist");
        b.HasMany(x => x.Participants).WithOne().HasForeignKey(p => p.TaskId)
            .HasConstraintName("fk_task_participants_tasks").OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Participants).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_participants");
        b.HasMany(x => x.Reviewers).WithOne().HasForeignKey(r => r.TaskId)
            .HasConstraintName("fk_task_reviewers_tasks").OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Reviewers).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_reviewers");

        b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId)
            .HasConstraintName("fk_tasks_work_items").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.ParentId)
            .HasConstraintName("fk_tasks_parent").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<TaskSeries>().WithMany().HasForeignKey(x => x.SeriesId)
            .HasConstraintName("fk_tasks_series").OnDelete(DeleteBehavior.SetNull);
        b.HasOne<LookupItem>().WithMany().HasForeignKey(x => x.TypeId)
            .HasConstraintName("fk_tasks_type").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Report>().WithMany().HasForeignKey(x => x.SourceReportId)
            .HasConstraintName("fk_tasks_source_report").OnDelete(DeleteBehavior.SetNull);
        b.HasOne<ReportRecommendation>().WithMany().HasForeignKey(x => x.SourceRecommendationId)
            .HasConstraintName("fk_tasks_source_recommendation").OnDelete(DeleteBehavior.SetNull);
        b.HasOne<Letter>().WithMany().HasForeignKey(x => x.SourceCorrespondenceId)
            .HasConstraintName("fk_tasks_source_correspondence").OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => x.SourceCorrespondenceId).HasFilter("source_correspondence_id IS NOT NULL").HasDatabaseName("ix_tasks_source_correspondence");
        b.HasIndex(x => x.SourceReportId).HasFilter("source_report_id IS NOT NULL").HasDatabaseName("ix_tasks_source_report");
        b.HasIndex(x => x.SourceRecommendationId).HasFilter("source_recommendation_id IS NOT NULL").HasDatabaseName("ix_tasks_source_recommendation");
        foreach (var (prop, name) in new (System.Linq.Expressions.Expression<Func<WorkTask, object?>>, string)[]
                 {
                     (x => x.AssigneeId, "assignee"), (x => x.AssignedById, "assigned_by"), (x => x.ReviewerId, "reviewer"),
                     (x => x.ReviewedById, "reviewed_by"), (x => x.CreatedById, "created_by"), (x => x.ArchivedById, "archived_by"),
                 })
            b.HasOne<ApplicationUser>().WithMany().HasForeignKey(prop).HasConstraintName($"fk_tasks_{name}").OnDelete(DeleteBehavior.Restrict);

        b.HasIndex(x => x.Reference).IsUnique().HasDatabaseName("ux_tasks_reference");
        b.HasIndex(x => new { x.ReferenceYear, x.ReferenceNumber }).IsUnique().HasDatabaseName("ux_tasks_year_number");
        b.HasIndex(x => new { x.AssigneeId, x.Status, x.DueDate }).HasDatabaseName("ix_tasks_assignee_status_due");
        b.HasIndex(x => new { x.WorkItemId, x.Status }).HasDatabaseName("ix_tasks_item_status");
        b.HasIndex(x => new { x.CreatedById, x.CreatedAtUtc }).IsDescending(false, true).HasDatabaseName("ix_tasks_creator");
        b.HasIndex(x => x.DueDate).HasFilter("due_date IS NOT NULL AND status IN ('todo','in_progress','in_review','on_hold')")
            .HasDatabaseName("ix_tasks_open_due");
        b.HasIndex(x => x.CompletedAtUtc).IsDescending().HasFilter("status = 'done'").HasDatabaseName("ix_tasks_done_recent");
        b.HasIndex(x => x.ParentId).HasFilter("parent_id IS NOT NULL").HasDatabaseName("ix_tasks_parent");
        b.HasIndex(x => x.ReleaseAtUtc).HasFilter("status = 'scheduled'").HasDatabaseName("ix_tasks_release");
        b.HasIndex(x => x.SeriesId).HasFilter("series_id IS NOT NULL").HasDatabaseName("ix_tasks_series");
        b.HasIndex(x => x.TypeId).HasDatabaseName("ix_tasks_type");
        b.HasIndex(x => x.AssignedById).HasDatabaseName("ix_tasks_assigned_by");
        b.HasIndex(x => x.ReviewerId).HasFilter("reviewer_id IS NOT NULL").HasDatabaseName("ix_tasks_reviewer");
        b.HasIndex(x => x.ReviewedById).HasFilter("reviewed_by_id IS NOT NULL").HasDatabaseName("ix_tasks_reviewed_by");
        b.HasIndex(x => x.ArchivedById).HasFilter("archived_by_id IS NOT NULL").HasDatabaseName("ix_tasks_archived_by");
        // ix_tasks_title_trgm (GIN pg_trgm) and ix_tasks_reference_prefix are created in the migration.
    }
}

internal sealed class TaskChecklistItemConfiguration : IEntityTypeConfiguration<TaskChecklistItem>
{
    public void Configure(EntityTypeBuilder<TaskChecklistItem> b)
    {
        b.ToTable("task_checklist_items", t => t.HasCheckConstraint("ck_task_checklist_done", "is_done = (done_at_utc IS NOT NULL)"));
        b.HasKey(x => x.Id).HasName("pk_task_checklist_items");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.TaskId).HasColumnName("task_id");
        b.Property(x => x.Position).HasColumnName("position");
        b.Property(x => x.Text).HasColumnName("text").HasMaxLength(TaskLimits.ChecklistTextMax).IsRequired();
        b.Property(x => x.IsDone).HasColumnName("is_done");
        b.Property(x => x.DoneById).HasColumnName("done_by_id");
        b.Property(x => x.DoneAtUtc).HasColumnName("done_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.DoneById)
            .HasConstraintName("fk_task_checklist_items_done_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.TaskId, x.Position }).HasDatabaseName("ix_task_checklist_task");
        b.HasIndex(x => x.DoneById).HasFilter("done_by_id IS NOT NULL").HasDatabaseName("ix_task_checklist_done_by");
    }
}

internal sealed class TaskParticipantConfiguration : IEntityTypeConfiguration<TaskParticipant>
{
    public void Configure(EntityTypeBuilder<TaskParticipant> b)
    {
        b.ToTable("task_participants");
        b.HasKey(x => new { x.TaskId, x.UserId }).HasName("pk_task_participants");
        b.Property(x => x.TaskId).HasColumnName("task_id");
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.AddedById).HasColumnName("added_by_id");
        b.Property(x => x.AddedAtUtc).HasColumnName("added_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_task_participants_users").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AddedById)
            .HasConstraintName("fk_task_participants_added_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.UserId, x.TaskId }).HasDatabaseName("ix_task_participants_user");
        b.HasIndex(x => x.AddedById).HasDatabaseName("ix_task_participants_added_by");
    }
}

internal sealed class TaskReviewerConfiguration : IEntityTypeConfiguration<TaskReviewer>
{
    public void Configure(EntityTypeBuilder<TaskReviewer> b)
    {
        b.ToTable("task_reviewers", t => t.HasCheckConstraint("ck_task_reviewers_source", "source IN ('item_supervisor','chosen')"));
        b.HasKey(x => new { x.TaskId, x.UserId }).HasName("pk_task_reviewers");
        b.Property(x => x.TaskId).HasColumnName("task_id");
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.Source).HasColumnName("source").HasMaxLength(16).IsRequired();
        b.Property(x => x.AddedAtUtc).HasColumnName("added_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_task_reviewers_users").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.UserId, x.TaskId }).HasDatabaseName("ix_task_reviewers_user");
    }
}

internal sealed class TaskActivityConfiguration : IEntityTypeConfiguration<TaskActivity>
{
    public void Configure(EntityTypeBuilder<TaskActivity> b)
    {
        b.ToTable("task_activities");
        b.HasKey(x => x.Id).HasName("pk_task_activities");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.TaskId).HasColumnName("task_id");
        b.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(40).IsRequired();
        b.Property(x => x.ActorId).HasColumnName("actor_id");
        b.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc");
        b.Property(x => x.Data).HasColumnName("data").HasColumnType("jsonb").IsRequired();
        b.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.TaskId)
            .HasConstraintName("fk_task_activities_tasks").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorId)
            .HasConstraintName("fk_task_activities_actor").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.TaskId, x.OccurredAtUtc, x.Id }).IsDescending(false, true, true).HasDatabaseName("ix_task_activities_task");
        b.HasIndex(x => x.ActorId).HasDatabaseName("ix_task_activities_actor");
    }
}

internal sealed class TaskUpdateConfiguration : IEntityTypeConfiguration<TaskUpdate>
{
    public void Configure(EntityTypeBuilder<TaskUpdate> b)
    {
        b.ToTable("task_updates", t => t.HasCheckConstraint("ck_task_updates_kind", "kind IN ('update','obstacle','delay')"));
        b.HasKey(x => x.Id).HasName("pk_task_updates");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.TaskId).HasColumnName("task_id");
        b.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(10).IsRequired();
        b.Property(x => x.Body).HasColumnName("body").HasMaxLength(TaskLimits.UpdateMax).IsRequired();
        b.Property(x => x.AuthorId).HasColumnName("author_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.TaskId)
            .HasConstraintName("fk_task_updates_tasks").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AuthorId)
            .HasConstraintName("fk_task_updates_author").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.TaskId, x.CreatedAtUtc, x.Id }).IsDescending(false, true, true).HasDatabaseName("ix_task_updates_task");
        b.HasIndex(x => x.AuthorId).HasDatabaseName("ix_task_updates_author");
    }
}

internal sealed class TaskCommentConfiguration : IEntityTypeConfiguration<TaskComment>
{
    public void Configure(EntityTypeBuilder<TaskComment> b)
    {
        b.ToTable("task_comments", t => t.HasCheckConstraint("ck_task_comments_body", "(deleted_at_utc IS NULL) = (body IS NOT NULL)"));
        b.HasKey(x => x.Id).HasName("pk_task_comments");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.TaskId).HasColumnName("task_id");
        b.Property(x => x.AuthorId).HasColumnName("author_id");
        b.Property(x => x.Body).HasColumnName("body").HasMaxLength(TaskLimits.CommentMax);
        b.PrimitiveCollection(x => x.MentionedUserIds).HasColumnName("mentioned_user_ids").HasDefaultValueSql("'{}'::uuid[]");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.EditedAtUtc).HasColumnName("edited_at_utc");
        b.Property(x => x.DeletedAtUtc).HasColumnName("deleted_at_utc");
        b.Ignore(x => x.IsDeleted);
        b.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.TaskId)
            .HasConstraintName("fk_task_comments_tasks").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AuthorId)
            .HasConstraintName("fk_task_comments_author").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.TaskId, x.CreatedAtUtc, x.Id }).HasDatabaseName("ix_task_comments_task");
        b.HasIndex(x => x.AuthorId).HasDatabaseName("ix_task_comments_author");
    }
}

internal sealed class TaskSeriesConfiguration : IEntityTypeConfiguration<TaskSeries>
{
    public void Configure(EntityTypeBuilder<TaskSeries> b)
    {
        b.ToTable("task_series", t =>
        {
            t.HasCheckConstraint("ck_task_series_frequency", "frequency IN ('weekly','monthly')");
            t.HasCheckConstraint("ck_task_series_day",
                "(frequency = 'weekly' AND day_value BETWEEN 0 AND 6) OR (frequency = 'monthly' AND day_value BETWEEN 1 AND 31)");
        });
        b.HasKey(x => x.Id).HasName("pk_task_series");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.WorkItemId).HasColumnName("work_item_id");
        b.Property(x => x.Frequency).HasColumnName("frequency").HasMaxLength(10).IsRequired();
        b.Property(x => x.DayValue).HasColumnName("day_value");
        b.Property(x => x.NextDueDate).HasColumnName("next_due_date");
        b.Property(x => x.EndsOn).HasColumnName("ends_on");
        b.Property(x => x.Template).HasColumnName("template").HasColumnType("jsonb").IsRequired();
        b.Property(x => x.Active).HasColumnName("active");
        b.Property(x => x.StoppedReason).HasColumnName("stopped_reason").HasMaxLength(40);
        b.Property(x => x.CreatedById).HasColumnName("created_by_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId)
            .HasConstraintName("fk_task_series_work_items").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById)
            .HasConstraintName("fk_task_series_created_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.NextDueDate).HasFilter("active").HasDatabaseName("ix_task_series_next");
        b.HasIndex(x => x.WorkItemId).HasFilter("work_item_id IS NOT NULL").HasDatabaseName("ix_task_series_item");
        b.HasIndex(x => x.CreatedById).HasDatabaseName("ix_task_series_created_by");
    }
}

internal sealed class TaskSettingsConfiguration : IEntityTypeConfiguration<TaskSettings>
{
    public void Configure(EntityTypeBuilder<TaskSettings> b)
    {
        b.ToTable("task_settings", t =>
        {
            t.HasCheckConstraint("ck_task_settings_singleton", "id = 1");
            t.HasCheckConstraint("ck_task_settings_due_soon", "due_soon_working_days BETWEEN 0 AND 10");
            t.HasCheckConstraint("ck_task_settings_board_done", "board_done_days BETWEEN 1 AND 90");
            t.HasCheckConstraint("ck_task_settings_lead", "recurrence_lead_days BETWEEN 1 AND 60");
        });
        b.HasKey(x => x.Id).HasName("pk_task_settings");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        // Sentinels = column defaults (same lesson as work_item_settings): a first save of 0 / false is sent, not defaulted.
        b.Property(x => x.DueSoonWorkingDays).HasColumnName("due_soon_working_days").HasDefaultValue((short)2).HasSentinel((short)2);
        b.Property(x => x.BoardDoneDays).HasColumnName("board_done_days").HasDefaultValue((short)14).HasSentinel((short)14);
        b.Property(x => x.RecurrenceLeadDays).HasColumnName("recurrence_lead_days").HasDefaultValue((short)7).HasSentinel((short)7);
        b.Property(x => x.DefaultRequiresReview).HasColumnName("default_requires_review").HasDefaultValue(false);
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_task_settings_updated_by").OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => x.UpdatedById).HasDatabaseName("ix_task_settings_updated_by");
    }
}

internal sealed class TaskDeadlineNoticeConfiguration : IEntityTypeConfiguration<TaskDeadlineNotice>
{
    public void Configure(EntityTypeBuilder<TaskDeadlineNotice> b)
    {
        b.ToTable("task_deadline_notices", t => t.HasCheckConstraint("ck_task_deadline_notices_step", "step IN ('due_soon','overdue')"));
        b.HasKey(x => new { x.TaskId, x.Step, x.DueDate }).HasName("pk_task_deadline_notices");
        b.Property(x => x.TaskId).HasColumnName("task_id");
        b.Property(x => x.Step).HasColumnName("step").HasMaxLength(10).IsRequired();
        b.Property(x => x.DueDate).HasColumnName("due_date");
        b.Property(x => x.SentAtUtc).HasColumnName("sent_at_utc");
        b.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.TaskId)
            .HasConstraintName("fk_task_deadline_notices_tasks").OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TaskAttachmentConfiguration : IEntityTypeConfiguration<TaskAttachment>
{
    public void Configure(EntityTypeBuilder<TaskAttachment> b)
    {
        b.ToTable("task_attachments", t =>
        {
            t.HasCheckConstraint("ck_task_attachments_kind", "kind IN ('pdf','word','excel','powerpoint','markdown','text','csv','image')");
            t.HasCheckConstraint("ck_task_attachments_scan", "scan_status IN ('clean','pending','skipped')");
            t.HasCheckConstraint("ck_task_attachments_size", "size_bytes > 0");
            t.HasCheckConstraint("ck_task_attachments_removed", "(removed_at_utc IS NULL) = (removed_by_id IS NULL)");
        });
        b.HasKey(x => x.Id).HasName("pk_task_attachments");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.TaskId).HasColumnName("task_id");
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
        b.Property(x => x.RemovalReason).HasColumnName("removal_reason").HasMaxLength(TaskLimits.ReasonMax);
        b.Property(x => x.PurgedAtUtc).HasColumnName("purged_at_utc");
        b.Ignore(x => x.IsRemoved);
        b.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.TaskId)
            .HasConstraintName("fk_task_attachments_tasks").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UploadedById)
            .HasConstraintName("fk_task_attachments_uploaded_by").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RemovedById)
            .HasConstraintName("fk_task_attachments_removed_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.StorageKey).IsUnique().HasDatabaseName("ux_task_attachments_storage");
        b.HasIndex(x => new { x.TaskId, x.UploadedAtUtc }).IsDescending(false, true).HasDatabaseName("ix_task_attachments_task");
        b.HasIndex(x => new { x.TaskId, x.Sha256 }).IsUnique().HasFilter("removed_at_utc IS NULL")
            .HasDatabaseName("ux_task_attachments_active_hash");
        b.HasIndex(x => x.RemovedAtUtc).HasFilter("removed_at_utc IS NOT NULL AND purged_at_utc IS NULL")
            .HasDatabaseName("ix_task_attachments_purge");
        b.HasIndex(x => x.UploadedAtUtc).HasFilter("scan_status = 'pending'").HasDatabaseName("ix_task_attachments_pending_scan");
        b.HasIndex(x => x.UploadedById).HasDatabaseName("ix_task_attachments_uploaded_by");
        b.HasIndex(x => x.RemovedById).HasDatabaseName("ix_task_attachments_removed_by");
    }
}

internal sealed class CalendarEventConfiguration : IEntityTypeConfiguration<CalendarEvent>
{
    public void Configure(EntityTypeBuilder<CalendarEvent> b)
    {
        b.ToTable("calendar_events", t =>
        {
            t.HasCheckConstraint("ck_calendar_events_type", "type IN ('meeting','follow_up','legal_date')");
            t.HasCheckConstraint("ck_calendar_events_status", "status IN ('scheduled','cancelled')");
            t.HasCheckConstraint("ck_calendar_events_verification", "verification IN ('not_verified','verified')");
            t.HasCheckConstraint("ck_calendar_events_time",
                "(start_time IS NULL AND end_time IS NULL) OR (start_time IS NOT NULL AND (end_time IS NULL OR end_time > start_time))");
            t.HasCheckConstraint("ck_calendar_events_legal",
                "((type = 'legal_date') = (verification IS NOT NULL)) AND (type <> 'legal_date' OR (source_note IS NOT NULL AND verifier_id IS NOT NULL))");
            t.HasCheckConstraint("ck_calendar_events_verifier", "verifier_id IS DISTINCT FROM created_by_id");
            t.HasCheckConstraint("ck_calendar_events_repeat",
                "(frequency IS NULL AND day_value IS NULL AND repeat_until IS NULL) OR (frequency = 'weekly' AND day_value BETWEEN 0 AND 6) "
                + "OR (frequency = 'monthly' AND day_value BETWEEN 1 AND 31)");
            t.HasCheckConstraint("ck_calendar_events_cancel", "(status = 'cancelled') = (cancelled_at_utc IS NOT NULL)");
        });
        b.HasKey(x => x.Id).HasName("pk_calendar_events");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.WorkItemId).HasColumnName("work_item_id");
        b.Property(x => x.Type).HasColumnName("type").HasMaxLength(12).IsRequired();
        b.Property(x => x.Title).HasColumnName("title").HasMaxLength(CalendarLimits.TitleMax).IsRequired();
        b.Property(x => x.EventDate).HasColumnName("event_date");
        b.Property(x => x.StartTime).HasColumnName("start_time");
        b.Property(x => x.EndTime).HasColumnName("end_time");
        b.Property(x => x.LocationNote).HasColumnName("location_note").HasMaxLength(CalendarLimits.NoteMax);
        b.Property(x => x.SourceNote).HasColumnName("source_note").HasMaxLength(CalendarLimits.SourceNoteMax);
        b.Property(x => x.Frequency).HasColumnName("frequency").HasMaxLength(10);
        b.Property(x => x.DayValue).HasColumnName("day_value");
        b.Property(x => x.RepeatUntil).HasColumnName("repeat_until");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(10).IsRequired();
        b.Property(x => x.CancelReason).HasColumnName("cancel_reason").HasMaxLength(TaskLimits.ReasonMax);
        b.Property(x => x.CancelledAtUtc).HasColumnName("cancelled_at_utc");
        b.Property(x => x.Verification).HasColumnName("verification").HasMaxLength(15);
        b.Property(x => x.VerifierId).HasColumnName("verifier_id");
        b.Property(x => x.VerifiedAtUtc).HasColumnName("verified_at_utc");
        b.Property(x => x.VerificationNote).HasColumnName("verification_note").HasMaxLength(TaskLimits.ReasonMax);
        b.Property(x => x.CreatedById).HasColumnName("created_by_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.IsLegalDate);
        b.Ignore(x => x.IsCancelled);
        b.Ignore(x => x.IsRecurring);
        b.HasMany(x => x.People).WithOne().HasForeignKey(p => p.EventId)
            .HasConstraintName("fk_calendar_event_people_events").OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.People).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_people");
        b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId)
            .HasConstraintName("fk_calendar_events_work_items").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.VerifierId)
            .HasConstraintName("fk_calendar_events_verifier").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById)
            .HasConstraintName("fk_calendar_events_created_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.EventDate).HasFilter("frequency IS NULL").HasDatabaseName("ix_calendar_events_date");
        b.HasIndex(x => new { x.EventDate, x.RepeatUntil }).HasFilter("frequency IS NOT NULL").HasDatabaseName("ix_calendar_events_recurring");
        b.HasIndex(x => x.WorkItemId).HasFilter("work_item_id IS NOT NULL").HasDatabaseName("ix_calendar_events_item");
        b.HasIndex(x => x.CreatedById).HasDatabaseName("ix_calendar_events_creator");
        b.HasIndex(x => x.VerifierId).HasFilter("verifier_id IS NOT NULL").HasDatabaseName("ix_calendar_events_verifier");
    }
}

internal sealed class CalendarEventPersonConfiguration : IEntityTypeConfiguration<CalendarEventPerson>
{
    public void Configure(EntityTypeBuilder<CalendarEventPerson> b)
    {
        b.ToTable("calendar_event_people");
        b.HasKey(x => new { x.EventId, x.UserId }).HasName("pk_calendar_event_people");
        b.Property(x => x.EventId).HasColumnName("event_id");
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.AddedAtUtc).HasColumnName("added_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_calendar_event_people_users").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.UserId, x.EventId }).HasDatabaseName("ix_calendar_event_people_user");
    }
}
