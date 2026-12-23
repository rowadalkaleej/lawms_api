namespace Infrastructure.Persistence.Configurations;

// Feature 08 tables (04-schema §2, 09 schema additions). Every foreign key has an index (same rule as Features 03–07).
// No column defaults on the settings row: EF always sends the values (F05 sentinel lesson), the migration inserts the row.

internal sealed class KpiFactConfiguration : IEntityTypeConfiguration<KpiFact>
{
    public void Configure(EntityTypeBuilder<KpiFact> b)
    {
        b.ToTable("kpi_facts", t =>
        {
            t.HasCheckConstraint("ck_kpi_facts_kind", "kind IN ('task_assigned','task_finished','review_decided','routing_finished'," +
                                                      "'work_item_finished','task_evaluated','report_submitted','report_decided'," +
                                                      "'letter_started','letter_answered','letter_approved','letter_sent','letter_deadline_changed','letter_reopened')");
            t.HasCheckConstraint("ck_kpi_facts_subject_kind", "subject_kind IN ('task','routing','work_item','report','correspondence')");
            t.HasCheckConstraint("ck_kpi_facts_level", "level IN ('internal','confidential','restricted')");
            t.HasCheckConstraint("ck_kpi_facts_minutes", "working_minutes IS NULL OR working_minutes >= 0");
            t.HasCheckConstraint("ck_kpi_facts_ack_minutes", "acknowledge_minutes IS NULL OR acknowledge_minutes >= 0");
            t.HasCheckConstraint("ck_kpi_facts_score", "score IS NULL OR score BETWEEN 1 AND 5");
            t.HasCheckConstraint("ck_kpi_facts_source", "source IN ('live','backfill')");
        });
        b.HasKey(x => x.Id).HasName("pk_kpi_facts");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(30).IsRequired();
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc");
        b.Property(x => x.OccurredOn).HasColumnName("occurred_on");
        b.Property(x => x.SubjectKind).HasColumnName("subject_kind").HasMaxLength(20).IsRequired();
        b.Property(x => x.SubjectId).HasColumnName("subject_id");
        b.Property(x => x.RecordId).HasColumnName("record_id");
        b.Property(x => x.WorkItemId).HasColumnName("work_item_id");
        b.Property(x => x.Level).HasColumnName("level").HasMaxLength(20).IsRequired();
        b.Property(x => x.CategoryId).HasColumnName("category_id");
        b.Property(x => x.TaskTypeId).HasColumnName("task_type_id");
        b.Property(x => x.Outcome).HasColumnName("outcome").HasMaxLength(30);
        b.Property(x => x.Priority).HasColumnName("priority").HasMaxLength(10);
        b.Property(x => x.Complexity).HasColumnName("complexity").HasMaxLength(10);
        b.Property(x => x.DueDate).HasColumnName("due_date");
        b.Property(x => x.OnTime).HasColumnName("on_time");
        b.Property(x => x.Extended).HasColumnName("extended");
        b.Property(x => x.Excused).HasColumnName("excused");
        b.Property(x => x.WorkingMinutes).HasColumnName("working_minutes");
        b.Property(x => x.AcknowledgeMinutes).HasColumnName("acknowledge_minutes");
        b.Property(x => x.Reviewed).HasColumnName("reviewed");
        b.Property(x => x.ReworkCount).HasColumnName("rework_count");
        b.Property(x => x.EstimatedHours).HasColumnName("estimated_hours").HasPrecision(7, 2);
        b.Property(x => x.ActualHours).HasColumnName("actual_hours").HasPrecision(7, 2);
        b.Property(x => x.Score).HasColumnName("score").HasPrecision(3, 2);
        b.Property(x => x.Purpose).HasColumnName("purpose").HasMaxLength(20);
        b.Property(x => x.Source).HasColumnName("source").HasMaxLength(10).IsRequired();

        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_kpi_facts_user").OnDelete(DeleteBehavior.Restrict);
        // Q8: facts may outlive their item; the level column keeps the confidentiality it had.
        b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId)
            .HasConstraintName("fk_kpi_facts_work_item").OnDelete(DeleteBehavior.SetNull);

        // One completion / item result / evaluation / routing answer per subject (replaced on re-do)
        b.HasIndex(x => new { x.Kind, x.SubjectId }, "ux_kpi_facts_single").IsUnique()
            .HasFilter("kind IN ('task_finished','work_item_finished','task_evaluated','routing_finished')");
        // One assignment per (task, person, day)
        b.HasIndex(x => new { x.SubjectId, x.UserId, x.OccurredOn }, "ux_kpi_facts_assigned").IsUnique()
            .HasFilter("kind = 'task_assigned'");
        b.HasIndex(x => new { x.UserId, x.Kind, x.OccurredOn }, "ix_kpi_facts_user_kind_day")
            .IncludeProperties(x => new { x.WorkItemId, x.Level, x.Outcome, x.OnTime, x.WorkingMinutes });
        // Covers the team page's median values (03-design §14): an index-only scan instead of reading the table.
        b.HasIndex(x => new { x.Kind, x.OccurredOn }, "ix_kpi_facts_kind_day")
            .IncludeProperties(x => new { x.CategoryId, x.WorkItemId, x.Level, x.UserId, x.Outcome, x.WorkingMinutes, x.Score });
        b.HasIndex(x => x.WorkItemId, "ix_kpi_facts_item").HasFilter("work_item_id IS NOT NULL");
        // Completion rate counts done tasks DUE in the period, whenever they were finished (03-design §6.2).
        b.HasIndex(x => new { x.Kind, x.DueDate }, "ix_kpi_facts_kind_due").HasFilter("due_date IS NOT NULL")
            .IncludeProperties(x => new { x.UserId, x.Outcome, x.WorkItemId, x.Level });
        b.HasIndex(x => x.RecordId, "ix_kpi_facts_record");
    }
}

internal sealed class TaskEvaluationConfiguration : IEntityTypeConfiguration<TaskEvaluation>
{
    public void Configure(EntityTypeBuilder<TaskEvaluation> b)
    {
        b.ToTable("task_evaluations", t =>
        {
            foreach (var c in new[] { "accuracy", "completeness", "timeliness", "professionalism", "responsiveness" })
            {
                t.HasCheckConstraint($"ck_task_evaluations_{c}", $"{c} IS NULL OR {c} BETWEEN 1 AND 5");
                t.HasCheckConstraint($"ck_task_evaluations_self_{c}", $"self_{c} IS NULL OR self_{c} BETWEEN 1 AND 5");
            }
            t.HasCheckConstraint("ck_task_evaluations_not_self", "evaluator_id IS NULL OR evaluator_id <> assignee_id");
        });
        b.HasKey(x => x.TaskId).HasName("pk_task_evaluations");
        b.Property(x => x.TaskId).HasColumnName("task_id").ValueGeneratedNever();
        b.Property(x => x.AssigneeId).HasColumnName("assignee_id");
        b.Property(x => x.EvaluatorId).HasColumnName("evaluator_id");
        b.Property(x => x.Accuracy).HasColumnName("accuracy");
        b.Property(x => x.Completeness).HasColumnName("completeness");
        b.Property(x => x.Timeliness).HasColumnName("timeliness");
        b.Property(x => x.Professionalism).HasColumnName("professionalism");
        b.Property(x => x.Responsiveness).HasColumnName("responsiveness");
        b.Property(x => x.Note).HasColumnName("note").HasMaxLength(KpiLimits.NoteMax);
        b.Property(x => x.EvaluatedAtUtc).HasColumnName("evaluated_at_utc");
        b.Property(x => x.EvaluationUpdatedAtUtc).HasColumnName("evaluation_updated_at_utc");
        b.Property(x => x.SelfAccuracy).HasColumnName("self_accuracy");
        b.Property(x => x.SelfCompleteness).HasColumnName("self_completeness");
        b.Property(x => x.SelfTimeliness).HasColumnName("self_timeliness");
        b.Property(x => x.SelfProfessionalism).HasColumnName("self_professionalism");
        b.Property(x => x.SelfResponsiveness).HasColumnName("self_responsiveness");
        b.Property(x => x.SelfNote).HasColumnName("self_note").HasMaxLength(KpiLimits.NoteMax);
        b.Property(x => x.SelfAtUtc).HasColumnName("self_at_utc");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.HasEvaluation);
        b.Ignore(x => x.HasSelf);
        b.Ignore(x => x.Average);
        b.Ignore(x => x.SelfAverage);
        b.Ignore(x => x.IsEmpty);
        b.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.TaskId)
            .HasConstraintName("fk_task_evaluations_task").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AssigneeId)
            .HasConstraintName("fk_task_evaluations_assignee").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.EvaluatorId)
            .HasConstraintName("fk_task_evaluations_evaluator").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.AssigneeId, x.CreatedAtUtc }, "ix_task_evaluations_assignee").IsDescending(false, true);
        b.HasIndex(x => x.EvaluatorId, "ix_task_evaluations_evaluator");
    }
}

internal sealed class KpiSettingsConfiguration : IEntityTypeConfiguration<KpiSettings>
{
    public void Configure(EntityTypeBuilder<KpiSettings> b)
    {
        b.ToTable("kpi_settings", t =>
        {
            t.HasCheckConstraint("ck_kpi_settings_singleton", "id = 1");
            t.HasCheckConstraint("ck_kpi_settings_capacity", "capacity_points BETWEEN 1 AND 200");
            t.HasCheckConstraint("ck_kpi_settings_weights", "weight_simple BETWEEN 0 AND 10 AND weight_moderate BETWEEN 0 AND 10 AND weight_complex BETWEEN 0 AND 10");
            t.HasCheckConstraint("ck_kpi_settings_levels", "light_below_percent BETWEEN 1 AND 300 AND high_above_percent BETWEEN 1 AND 300 AND light_below_percent < high_above_percent");
            t.HasCheckConstraint("ck_kpi_settings_rates", "good_rate_percent BETWEEN 1 AND 100 AND warn_rate_percent BETWEEN 1 AND 100 AND warn_rate_percent < good_rate_percent");
            t.HasCheckConstraint("ck_kpi_settings_due_soon", "due_soon_days BETWEEN 1 AND 30");
            t.HasCheckConstraint("ck_kpi_settings_min_records", "min_records BETWEEN 1 AND 50");
            t.HasCheckConstraint("ck_kpi_settings_edit_days", "evaluation_edit_days BETWEEN 0 AND 30");
            t.HasCheckConstraint("ck_kpi_settings_overdue_alert", "overdue_alert_count BETWEEN 1 AND 100");
        });
        b.HasKey(x => x.Id).HasName("pk_kpi_settings");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.CapacityPoints).HasColumnName("capacity_points");
        b.Property(x => x.WeightSimple).HasColumnName("weight_simple");
        b.Property(x => x.WeightModerate).HasColumnName("weight_moderate");
        b.Property(x => x.WeightComplex).HasColumnName("weight_complex");
        b.Property(x => x.LightBelowPercent).HasColumnName("light_below_percent");
        b.Property(x => x.HighAbovePercent).HasColumnName("high_above_percent");
        b.Property(x => x.DueSoonDays).HasColumnName("due_soon_days");
        b.Property(x => x.MinRecords).HasColumnName("min_records");
        b.Property(x => x.GoodRatePercent).HasColumnName("good_rate_percent");
        b.Property(x => x.WarnRatePercent).HasColumnName("warn_rate_percent");
        b.Property(x => x.DefaultPeriod).HasColumnName("default_period").HasMaxLength(20).IsRequired();
        b.Property(x => x.EvaluationEditDays).HasColumnName("evaluation_edit_days");
        b.Property(x => x.OverdueAlertCount).HasColumnName("overdue_alert_count");
        b.Property(x => x.DigestEnabled).HasColumnName("digest_enabled");
        b.Property(x => x.BackfilledAtUtc).HasColumnName("backfilled_at_utc");
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Ignore(x => x.Values);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_kpi_settings_updated_by").OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => x.UpdatedById, "ix_kpi_settings_updated_by");
    }
}

internal sealed class KpiPersonCapacityConfiguration : IEntityTypeConfiguration<KpiPersonCapacity>
{
    public void Configure(EntityTypeBuilder<KpiPersonCapacity> b)
    {
        b.ToTable("kpi_person_capacity", t => t.HasCheckConstraint("ck_kpi_person_capacity_points", "capacity_points BETWEEN 0 AND 200"));
        b.HasKey(x => x.UserId).HasName("pk_kpi_person_capacity");
        b.Property(x => x.UserId).HasColumnName("user_id").ValueGeneratedNever();
        b.Property(x => x.CapacityPoints).HasColumnName("capacity_points");
        b.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(KpiLimits.CapacityReasonMax).IsRequired();
        b.Property(x => x.ValidUntil).HasColumnName("valid_until");
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_kpi_person_capacity_user").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_kpi_person_capacity_updated_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.UpdatedById, "ix_kpi_person_capacity_updated_by");
    }
}

internal sealed class KpiTargetConfiguration : IEntityTypeConfiguration<KpiTarget>
{
    public void Configure(EntityTypeBuilder<KpiTarget> b)
    {
        b.ToTable("kpi_targets", t =>
        {
            t.HasCheckConstraint("ck_kpi_targets_direction", "direction IN ('higher','lower')");
            t.HasCheckConstraint("ck_kpi_targets_margin", "warn_margin >= 0");
        });
        b.HasKey(x => x.KpiCode).HasName("pk_kpi_targets");
        b.Property(x => x.KpiCode).HasColumnName("kpi_code").HasMaxLength(40);
        b.Property(x => x.Target).HasColumnName("target").HasPrecision(7, 2);
        b.Property(x => x.Direction).HasColumnName("direction").HasMaxLength(6).IsRequired();
        b.Property(x => x.WarnMargin).HasColumnName("warn_margin").HasPrecision(7, 2);
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_kpi_targets_updated_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.UpdatedById, "ix_kpi_targets_updated_by");
    }
}

internal sealed class TaskDelayExcuseConfiguration : IEntityTypeConfiguration<TaskDelayExcuse>
{
    public void Configure(EntityTypeBuilder<TaskDelayExcuse> b)
    {
        b.ToTable("task_delay_excuses", t =>
        {
            t.HasCheckConstraint("ck_task_delay_excuses_kind", "reason_kind IN ('external_party','authority_schedule','waiting_information','other')");
            t.HasCheckConstraint("ck_task_delay_excuses_decision", "decision IS NULL OR decision IN ('approved','rejected')");
            t.HasCheckConstraint("ck_task_delay_excuses_not_self", "decided_by_id IS NULL OR decided_by_id <> requested_by_id");
        });
        b.HasKey(x => x.TaskId).HasName("pk_task_delay_excuses");
        b.Property(x => x.TaskId).HasColumnName("task_id").ValueGeneratedNever();
        b.Property(x => x.ReasonKind).HasColumnName("reason_kind").HasMaxLength(30).IsRequired();
        b.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(KpiLimits.ReasonMax).IsRequired();
        b.Property(x => x.RequestedById).HasColumnName("requested_by_id");
        b.Property(x => x.RequestedAtUtc).HasColumnName("requested_at_utc");
        b.Property(x => x.Decision).HasColumnName("decision").HasMaxLength(10);
        b.Property(x => x.DecidedById).HasColumnName("decided_by_id");
        b.Property(x => x.DecidedAtUtc).HasColumnName("decided_at_utc");
        b.Property(x => x.Note).HasColumnName("note").HasMaxLength(KpiLimits.NoteMax);
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.IsPending);
        b.Ignore(x => x.IsApproved);
        b.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.TaskId)
            .HasConstraintName("fk_task_delay_excuses_task").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RequestedById)
            .HasConstraintName("fk_task_delay_excuses_requested_by").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.DecidedById)
            .HasConstraintName("fk_task_delay_excuses_decided_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.RequestedById, "ix_task_delay_excuses_requested_by");
        b.HasIndex(x => x.DecidedById, "ix_task_delay_excuses_decided_by");
    }
}

internal sealed class TaskTimeEntryConfiguration : IEntityTypeConfiguration<TaskTimeEntry>
{
    public void Configure(EntityTypeBuilder<TaskTimeEntry> b)
    {
        b.ToTable("task_time_entries", t =>
        {
            t.HasCheckConstraint("ck_task_time_entries_minutes", "minutes IS NULL OR minutes BETWEEN 1 AND 1440 OR (source = 'migrated' AND minutes > 0)");
            t.HasCheckConstraint("ck_task_time_entries_running", "minutes IS NOT NULL OR started_at_utc IS NOT NULL");
            t.HasCheckConstraint("ck_task_time_entries_source", "source IN ('timer','manual','migrated')");
        });
        b.HasKey(x => x.Id).HasName("pk_task_time_entries");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.TaskId).HasColumnName("task_id");
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.WorkDate).HasColumnName("work_date");
        b.Property(x => x.Minutes).HasColumnName("minutes");
        b.Property(x => x.StartedAtUtc).HasColumnName("started_at_utc");
        b.Property(x => x.Note).HasColumnName("note").HasMaxLength(KpiLimits.TimeNoteMax);
        b.Property(x => x.Source).HasColumnName("source").HasMaxLength(10).IsRequired();
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Ignore(x => x.IsRunning);
        b.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.TaskId)
            .HasConstraintName("fk_task_time_entries_task").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_task_time_entries_user").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.TaskId, "ix_time_entries_task");
        b.HasIndex(x => new { x.UserId, x.WorkDate }, "ix_time_entries_user_day");
        b.HasIndex(x => x.UserId, "ux_time_entries_running").IsUnique().HasFilter("minutes IS NULL");
    }
}
