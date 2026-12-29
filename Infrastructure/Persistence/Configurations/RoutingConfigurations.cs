namespace Infrastructure.Persistence.Configurations;

// Feature 07 tables (04-schema §2). Every foreign key has an index (same rule as Features 03–06).
// routing_counters and the trigram index are created in the migration (raw SQL), like task_counters.

internal sealed class RoutingConfiguration : IEntityTypeConfiguration<Routing>
{
    private const string Purposes = "('action','response','coordination','information','delegation','transfer')";
    private const string OpenFilter = "status IN ('received','in_action')";

    public void Configure(EntityTypeBuilder<Routing> b)
    {
        b.ToTable("routings", t =>
        {
            t.HasCheckConstraint("ck_routings_subject_kind", "subject_kind IN ('work_item','task','report','correspondence','document')");
            t.HasCheckConstraint("ck_routings_purpose", $"purpose IN {Purposes}");
            t.HasCheckConstraint("ck_routings_priority", "priority IN ('low','medium','high','urgent')");
            t.HasCheckConstraint("ck_routings_status", "status IN ('received','in_action','completed','returned','cancelled')");
            t.HasCheckConstraint("ck_routings_cancel_cause_value",
                "cancel_cause IS NULL OR cancel_cause IN ('sender','record_closed','record_cancelled','access_removed','record_reassigned','record_archived')");
            t.HasCheckConstraint("ck_routings_chain_depth", "chain_depth BETWEEN 0 AND 10");
            t.HasCheckConstraint("ck_routings_not_self", "from_user_id <> to_user_id");
            t.HasCheckConstraint("ck_routings_info_no_due", "purpose NOT IN ('information','transfer') OR due_date IS NULL");
            t.HasCheckConstraint("ck_routings_finished", "(status IN ('received','in_action')) = (finished_at_utc IS NULL)");
            t.HasCheckConstraint("ck_routings_returned_reason", "status <> 'returned' OR return_reason IS NOT NULL");
            t.HasCheckConstraint("ck_routings_cancel_cause", "(status = 'cancelled') = (cancel_cause IS NOT NULL)");
        });
        b.HasKey(x => x.Id).HasName("pk_routings");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Reference).HasColumnName("reference").HasMaxLength(20).IsRequired();
        b.Property(x => x.ReferenceYear).HasColumnName("reference_year");
        b.Property(x => x.ReferenceNumber).HasColumnName("reference_number");
        b.Property(x => x.SendId).HasColumnName("send_id");
        b.Property(x => x.SubjectKind).HasColumnName("subject_kind").HasMaxLength(20).IsRequired();
        b.Property(x => x.SubjectId).HasColumnName("subject_id");
        b.Property(x => x.WorkItemId).HasColumnName("work_item_id");
        b.Property(x => x.Purpose).HasColumnName("purpose").HasMaxLength(20).IsRequired();
        b.Property(x => x.FromUserId).HasColumnName("from_user_id");
        b.Property(x => x.ToUserId).HasColumnName("to_user_id");
        b.Property(x => x.ParentId).HasColumnName("parent_id");
        b.Property(x => x.ResentFromId).HasColumnName("resent_from_id");
        b.Property(x => x.ChainDepth).HasColumnName("chain_depth").HasDefaultValue((short)0).HasSentinel((short)0);
        b.Property(x => x.Instructions).HasColumnName("instructions").HasMaxLength(RoutingLimits.InstructionsMax);
        b.Property(x => x.Priority).HasColumnName("priority").HasMaxLength(10).IsRequired();
        b.Property(x => x.DueDate).HasColumnName("due_date");
        b.Property(x => x.RequiresAck).HasColumnName("requires_ack");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(12).IsRequired();
        b.Property(x => x.Response).HasColumnName("response").HasMaxLength(RoutingLimits.ResponseMax);
        b.Property(x => x.ReturnReason).HasColumnName("return_reason").HasMaxLength(RoutingLimits.ReasonMax);
        b.Property(x => x.CancelReason).HasColumnName("cancel_reason").HasMaxLength(RoutingLimits.ReasonMax);
        b.Property(x => x.CancelCause).HasColumnName("cancel_cause").HasMaxLength(20);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.AcknowledgedAtUtc).HasColumnName("acknowledged_at_utc");
        b.Property(x => x.StartedAtUtc).HasColumnName("started_at_utc");
        b.Property(x => x.FinishedAtUtc).HasColumnName("finished_at_utc");
        b.Property(x => x.FinishedById).HasColumnName("finished_by_id");
        b.Property(x => x.OverdueNotifiedFor).HasColumnName("overdue_notified_for");
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.IsOpen);
        b.Ignore(x => x.IsAcknowledged);

        b.HasOne<RoutingSend>().WithMany().HasForeignKey(x => x.SendId)
            .HasConstraintName("fk_routings_send").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId)
            .HasConstraintName("fk_routings_work_items").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Routing>().WithMany().HasForeignKey(x => x.ParentId)
            .HasConstraintName("fk_routings_parent").OnDelete(DeleteBehavior.SetNull);
        b.HasOne<Routing>().WithMany().HasForeignKey(x => x.ResentFromId)
            .HasConstraintName("fk_routings_resent_from").OnDelete(DeleteBehavior.SetNull);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.FromUserId)
            .HasConstraintName("fk_routings_from").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ToUserId)
            .HasConstraintName("fk_routings_to").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.FinishedById)
            .HasConstraintName("fk_routings_finished_by").OnDelete(DeleteBehavior.Restrict);

        b.HasIndex(x => x.Reference, "ux_routings_reference").IsUnique();
        b.HasIndex(x => new { x.ReferenceYear, x.ReferenceNumber }, "ux_routings_ref_number").IsUnique();
        // Inbox tabs (recipient side) and sender side: open rows first, newest first
        b.HasIndex(x => new { x.ToUserId, x.CreatedAtUtc }, "ix_routings_to_open").IsDescending(false, true).HasFilter(OpenFilter);
        b.HasIndex(x => new { x.ToUserId, x.CreatedAtUtc }, "ix_routings_to_all").IsDescending(false, true);
        b.HasIndex(x => new { x.FromUserId, x.CreatedAtUtc }, "ix_routings_from_open").IsDescending(false, true).HasFilter(OpenFilter);
        b.HasIndex(x => new { x.FromUserId, x.CreatedAtUtc }, "ix_routings_from_all").IsDescending(false, true);
        b.HasIndex(x => new { x.SubjectKind, x.SubjectId, x.CreatedAtUtc }, "ix_routings_subject").IsDescending(false, false, true);
        b.HasIndex(x => x.WorkItemId, "ix_routings_item_open").HasFilter(OpenFilter);
        b.HasIndex(x => x.WorkItemId, "ix_routings_work_item");
        // R10: one active delegation per record
        b.HasIndex(x => new { x.SubjectKind, x.SubjectId }, "ux_routings_one_delegation").IsUnique()
            .HasFilter("purpose = 'delegation' AND status IN ('received','in_action')");
        b.HasIndex(x => x.DueDate, "ix_routings_due_open").HasFilter("status IN ('received','in_action') AND due_date IS NOT NULL");
        b.HasIndex(x => x.ParentId, "ix_routings_parent").HasFilter("parent_id IS NOT NULL");
        b.HasIndex(x => x.ResentFromId, "ix_routings_resent_from").HasFilter("resent_from_id IS NOT NULL");
        b.HasIndex(x => x.SendId, "ix_routings_send");
        b.HasIndex(x => x.FinishedById, "ix_routings_finished_by").HasFilter("finished_by_id IS NOT NULL");
    }
}

internal sealed class RoutingSendConfiguration : IEntityTypeConfiguration<RoutingSend>
{
    public void Configure(EntityTypeBuilder<RoutingSend> b)
    {
        b.ToTable("routing_sends", t =>
        {
            t.HasCheckConstraint("ck_routing_sends_subject_kind", "subject_kind IN ('work_item','task','report','correspondence','document')");
            t.HasCheckConstraint("ck_routing_sends_purpose",
                "purpose IN ('action','response','coordination','information','delegation','transfer')");
            t.HasCheckConstraint("ck_routing_sends_count", "recipient_count BETWEEN 1 AND 50");
        });
        b.HasKey(x => x.Id).HasName("pk_routing_sends");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.SubjectKind).HasColumnName("subject_kind").HasMaxLength(20).IsRequired();
        b.Property(x => x.SubjectId).HasColumnName("subject_id");
        b.Property(x => x.WorkItemId).HasColumnName("work_item_id");
        b.Property(x => x.Purpose).HasColumnName("purpose").HasMaxLength(20).IsRequired();
        b.Property(x => x.FromUserId).HasColumnName("from_user_id");
        b.Property(x => x.RecipientCount).HasColumnName("recipient_count");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId)
            .HasConstraintName("fk_routing_sends_work_items").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.FromUserId)
            .HasConstraintName("fk_routing_sends_from").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.FromUserId, x.CreatedAtUtc }, "ix_routing_sends_from").IsDescending(false, true);
        b.HasIndex(x => x.WorkItemId, "ix_routing_sends_work_item");
        b.HasIndex(x => new { x.SubjectKind, x.SubjectId }, "ix_routing_sends_subject");
    }
}

internal sealed class RoutingSettingsConfiguration : IEntityTypeConfiguration<RoutingSettings>
{
    public void Configure(EntityTypeBuilder<RoutingSettings> b)
    {
        b.ToTable("inbox_settings", t =>
        {
            t.HasCheckConstraint("ck_inbox_settings_singleton", "id = 1");
            t.HasCheckConstraint("ck_inbox_settings_default_days", "default_response_working_days BETWEEN 0 AND 30");
            t.HasCheckConstraint("ck_inbox_settings_max_recipients", "max_recipients BETWEEN 1 AND 50");
            t.HasCheckConstraint("ck_inbox_settings_completed_days", "completed_tab_days BETWEEN 7 AND 365");
        });
        b.HasKey(x => x.Id).HasName("pk_inbox_settings");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        // Sentinels = column defaults (F05 lesson): a first save of 0 / false is sent, not defaulted.
        b.Property(x => x.DefaultResponseWorkingDays).HasColumnName("default_response_working_days").HasDefaultValue((short)0).HasSentinel((short)0);
        b.Property(x => x.MaxRecipients).HasColumnName("max_recipients").HasDefaultValue((short)20).HasSentinel((short)20);
        b.Property(x => x.AllowForward).HasColumnName("allow_forward").HasDefaultValue(true).HasSentinel(true);
        b.Property(x => x.CompletedTabDays).HasColumnName("completed_tab_days").HasDefaultValue((short)90).HasSentinel((short)90);
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_inbox_settings_updated_by").OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => x.UpdatedById, "ix_inbox_settings_updated_by");
    }
}
