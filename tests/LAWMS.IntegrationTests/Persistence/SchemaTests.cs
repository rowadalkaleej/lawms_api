using AwesomeAssertions;
using LAWMS.IntegrationTests.Infrastructure;
using Npgsql;

namespace LAWMS.IntegrationTests.Persistence;

[Collection(ApiCollection.Name)]
public sealed class SchemaTests(LawmsApiFactory factory)
{
    private static readonly string[] ExpectedTables =
    [
        "audit_logs", "refresh_tokens", "role_claims", "roles", "user_claims", "user_logins",
        "user_permission_overrides", "user_photos", "user_roles", "user_sessions", "user_tokens", "users",
        // feature 03
        "job_titles", "job_title_roles", "user_availability", "lookup_items", "audit_event_settings",
        "audit_event_recipients", "audit_retention", "audit_supervisions",
        // feature 04
        "notification_events", "notifications", "email_deliveries", "notification_type_settings",
        "user_notification_preferences", "user_notification_settings", "pending_actions",
        "action_reminder_policies", "working_time_settings", "non_working_days",
        // feature 05
        "work_items", "work_item_people", "work_item_activities", "work_item_updates",
        "work_item_update_requests", "work_item_comments", "work_item_closure_requests",
        "work_item_settings", "work_item_attachments", "work_item_counters", "deleted_records",
        // feature 06
        "tasks", "task_counters", "task_series", "task_participants", "task_reviewers", "task_checklist_items",
        "task_activities", "task_updates", "task_comments", "task_settings", "task_deadline_notices", "task_attachments",
        "calendar_events", "calendar_event_people",
        // feature 07
        "routings", "routing_sends", "routing_counters", "inbox_settings",
        // feature 08
        "kpi_facts", "task_evaluations", "kpi_settings", "kpi_person_capacity", "kpi_targets", "task_delay_excuses",
        "task_time_entries",
        // feature 09: reports
        "report_templates", "report_template_sections", "report_template_steps", "reports", "report_counters", "report_people",
        "report_sections", "report_recommendations", "report_approval_steps", "report_versions", "report_approval_history",
        "report_activities", "report_comments", "report_attachments", "report_settings", "report_deadline_notices",
        "correspondence", "correspondence_counters", "correspondence_activities", "correspondence_attachments", "correspondence_deadline_notices",
        // feature 11: documents
        "documents", "document_counters", "document_people", "document_versions", "document_activities",
    ];

    [Fact]
    public async Task Migration_creates_all_tables_and_seeds_nothing()
    {
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        await conn.OpenAsync(TestContext.Current.CancellationToken);

        var tables = new List<string>();
        await using (var cmd = new NpgsqlCommand(
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'lawms' AND table_name <> '__ef_migrations_history'", conn))
        await using (var reader = await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken))
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
                tables.Add(reader.GetString(0));

        tables.Should().BeEquivalentTo(ExpectedTables);

        await factory.ResetDatabaseAsync();
        foreach (var table in new[] { "users", "roles", "role_claims", "user_roles", "job_titles", "lookup_items" })
        {
            await using var count = new NpgsqlCommand($"SELECT count(*) FROM lawms.{table}", conn);
            ((long)(await count.ExecuteScalarAsync(TestContext.Current.CancellationToken))!).Should().Be(0, $"{table} must not be seeded");
        }
    }
}
