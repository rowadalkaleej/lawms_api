using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Infrastructure.Persistence;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;

namespace LAWMS.IntegrationTests.Persistence;

/// <summary>
/// The AddDocuments migration (feature 11, 04-schema §2): each constraint and trigger refuses a bad write, and the migration goes
/// up, down and up again. The refusals run in a transaction that is never committed, so nothing is left for other tests.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DocumentSchemaTests(LawmsApiFactory factory)
{
    private const string Check = PostgresErrorCodes.CheckViolation;
    private const string Unique = PostgresErrorCodes.UniqueViolation;

    private const string OldKinds = "'work_item'::character varying, 'task'::character varying, 'report'::character varying, 'correspondence'::character varying";

    // ── documents ──

    [Theory]
    [InlineData("task_id = {task}, report_id = {report}", "ck_documents_one_link")]
    [InlineData("report_id = {report}, correspondence_id = {letter}", "ck_documents_one_link")]
    [InlineData("current_version = 2", "ck_documents_current")]
    [InlineData("current_version = 0", "ck_documents_current")]
    [InlineData("last_version = 51", "ck_documents_last_version")]
    [InlineData("last_version = 0, current_version = NULL", "ck_documents_last_version")]
    [InlineData("audience = 'named', work_item_id = {item}", "ck_documents_audience")]
    [InlineData("audience = 'everyone', confidentiality = 'restricted', work_item_id = {item}", "ck_documents_audience_value")]
    [InlineData("confidentiality = 'restricted'", "ck_documents_unlinked")]
    [InlineData("confidentiality = 'confidential', work_item_id = {item}", "ck_documents_confidentiality")]
    [InlineData("legal_hold_at_utc = now(), legal_hold_by_id = {user}", "ck_documents_hold")]
    [InlineData("legal_hold_reason = 'Claim expected'", "ck_documents_hold")]
    [InlineData("archived_at_utc = now(), archived_by_id = {user}", "ck_documents_archive")]
    [InlineData("archived_at_utc = now(), archive_reason = 'Finished'", "ck_documents_archive")]
    public async Task A_bad_document_is_refused(string set, string constraint)
    {
        await using var s = await ScenarioAsync();
        await s.RefusedAsync($"UPDATE lawms.documents SET {set} WHERE id = {{document}}", Check, constraint);
    }

    [Theory]
    [InlineData("work_item_id = {item}, task_id = {task}")]
    [InlineData("work_item_id = {item}, report_id = {report}")]
    [InlineData("correspondence_id = {letter}")]
    [InlineData("current_version = NULL")]
    [InlineData("last_version = 50, current_version = 50")]
    [InlineData("confidentiality = 'restricted', audience = 'named'")]
    [InlineData("confidentiality = 'restricted', work_item_id = {item}")]
    [InlineData("legal_hold_at_utc = now(), legal_hold_by_id = {user}, legal_hold_reason = 'Claim expected'")]
    [InlineData("archived_at_utc = now(), archived_by_id = {user}, archive_reason = 'Finished'")]
    public async Task A_good_document_is_accepted(string set)
    {
        await using var s = await ScenarioAsync();
        (await s.ExecuteAsync($"UPDATE lawms.documents SET {set} WHERE id = {{document}}")).Should().Be(1);
    }

    [Fact]
    public async Task A_reference_and_a_number_are_used_once()
    {
        await using var s = await ScenarioAsync();
        await s.RefusedAsync(InsertDocument("'DOC-2999-0001'", 2), Unique, "ux_documents_reference");
        await s.RefusedAsync(InsertDocument("'DOC-2999-0002'", 1), Unique, "ux_documents_number");
        (await s.ExecuteAsync(InsertDocument("'DOC-2999-0002'", 2))).Should().Be(1);
    }

    // ── versions ──

    [Theory]
    [InlineData("withdrawn_at_utc = now(), withdrawn_by_id = {user}", "ck_document_versions_withdrawn")]
    [InlineData("withdrawn_at_utc = now(), withdrawn_by_id = {user}, withdraw_reason = 'Wrong file', approved_at_utc = now(), approved_by_id = {other}",
        "ck_document_versions_withdrawn_approved")]
    [InlineData("approved_at_utc = now()", "ck_document_versions_approved")]
    [InlineData("approved_at_utc = now(), approved_by_id = {user}", "ck_document_versions_not_own")]
    [InlineData("approved_at_utc = now(), approved_by_id = {other}, approved_by_default = true", "ck_document_versions_default")]
    [InlineData("approved_by_default = true", "ck_document_versions_default")]
    [InlineData("scan_status = 'infected'", "ck_document_versions_scan")]
    public async Task A_bad_mark_on_a_version_is_refused(string set, string constraint)
    {
        await using var s = await ScenarioAsync();
        await s.RefusedAsync($"UPDATE lawms.document_versions SET {set} WHERE id = {{version}}", Check, constraint);
    }

    [Fact]
    public async Task Approving_a_withdrawn_version_is_refused()
    {
        await using var s = await ScenarioAsync();
        await s.ExecuteAsync("UPDATE lawms.document_versions SET withdrawn_at_utc = now(), withdrawn_by_id = {user}, withdraw_reason = 'Wrong file' WHERE id = {version}");
        await s.RefusedAsync("UPDATE lawms.document_versions SET approved_at_utc = now(), approved_by_id = {other} WHERE id = {version}",
            Check, "ck_document_versions_withdrawn_approved");
    }

    [Theory]
    [InlineData("scan_status = 'pending', scan_engine = 'test', scanned_at_utc = now()")]
    [InlineData("purged_at_utc = now()")]
    [InlineData("approved_at_utc = now(), approved_by_id = {other}")]
    [InlineData("approved_at_utc = now(), approved_by_id = {user}, approved_by_default = true")]
    [InlineData("withdrawn_at_utc = now(), withdrawn_by_id = {user}, withdraw_reason = 'Wrong file'")]
    public async Task Scan_approval_and_withdrawal_can_be_written_later(string set)
    {
        await using var s = await ScenarioAsync();
        (await s.ExecuteAsync($"UPDATE lawms.document_versions SET {set} WHERE id = {{version}}")).Should().Be(1);
    }

    [Theory]
    [InlineData("document_id = {document2}")]
    [InlineData("number = 2")]
    [InlineData("original_name = 'other.pdf'")]
    [InlineData("extension = '.docx'")]
    [InlineData("kind = 'word'")]
    [InlineData("content_type = 'text/plain'")]
    [InlineData("size_bytes = 11")]
    [InlineData("sha256 = repeat('b', 64)")]
    [InlineData("storage_key = 'other-key'")]
    [InlineData("uploaded_by_id = {other}")]
    [InlineData("uploaded_at_utc = uploaded_at_utc + interval '1 second'")]
    public async Task A_stored_file_never_changes(string set)
    {
        await using var s = await ScenarioAsync();
        await s.ExecuteAsync(InsertDocument("'DOC-2999-0002'", 2, "{document2}"));
        var error = await s.RefusedAsync($"UPDATE lawms.document_versions SET {set} WHERE id = {{version}}", Check);
        error.MessageText.Should().Be("document version is immutable");
    }

    [Theory]
    [InlineData("51", "'pdf'", "10", "ck_document_versions_number")]
    [InlineData("0", "'pdf'", "10", "ck_document_versions_number")]
    [InlineData("2", "'zip'", "10", "ck_document_versions_kind")]
    [InlineData("2", "'pdf'", "0", "ck_document_versions_size")]
    public async Task A_bad_file_is_refused(string number, string kind, string size, string constraint)
    {
        await using var s = await ScenarioAsync();
        await s.RefusedAsync(InsertVersion(number, "'key-2'", kind, size), Check, constraint);
    }

    [Fact]
    public async Task A_version_number_and_a_storage_key_are_used_once()
    {
        await using var s = await ScenarioAsync();
        await s.RefusedAsync(InsertVersion("1", "'key-2'"), Unique, "ux_document_versions_number");
        await s.RefusedAsync(InsertVersion("2", "{version}::text"), Unique, "ux_document_versions_storage");
        (await s.ExecuteAsync(InsertVersion("2", "'key-2'"))).Should().Be(1);
    }

    // ── legal hold and the linked record ──

    [Theory]
    [InlineData("DELETE FROM lawms.documents WHERE id = {document}")]
    [InlineData("DELETE FROM lawms.document_versions WHERE id = {version}")]
    public async Task A_held_document_and_its_versions_cannot_be_deleted(string delete)
    {
        await using var s = await ScenarioAsync();
        await s.ExecuteAsync("UPDATE lawms.documents SET legal_hold_at_utc = now(), legal_hold_by_id = {user}, legal_hold_reason = 'Claim expected' WHERE id = {document}");
        var error = await s.RefusedAsync(delete, PostgresErrorCodes.RestrictViolation);
        error.MessageText.Should().Be("document is under legal hold");

        await s.ExecuteAsync("UPDATE lawms.documents SET legal_hold_at_utc = NULL, legal_hold_by_id = NULL, legal_hold_reason = NULL WHERE id = {document}");
        (await s.ExecuteAsync(delete)).Should().Be(1, "the hold was released");
    }

    [Fact]
    public async Task Deleting_a_document_takes_its_versions_people_and_activities()
    {
        await using var s = await ScenarioAsync();
        (await s.ExecuteAsync("DELETE FROM lawms.documents WHERE id = {document}")).Should().Be(1);
        foreach (var table in new[] { "document_versions", "document_people", "document_activities" })
            (await s.CountAsync($"SELECT count(*) FROM lawms.{table} WHERE document_id = {{document}}")).Should().Be(0, table);
    }

    [Theory]
    [InlineData("work_item_id", "{item}", "work_items", "fk_documents_work_items")]
    [InlineData("task_id", "{task}", "tasks", "fk_documents_tasks")]
    [InlineData("report_id", "{report}", "reports", "fk_documents_reports")]
    [InlineData("correspondence_id", "{letter}", "correspondence", "fk_documents_correspondence")]
    public async Task A_record_that_has_a_document_cannot_be_deleted(string column, string record, string table, string constraint)
    {
        await using var s = await ScenarioAsync();
        await s.ExecuteAsync($"UPDATE lawms.documents SET {column} = {record} WHERE id = {{document}}");
        var delete = $"DELETE FROM lawms.{table} WHERE id = {record}";
        var error = await s.RefusedAsync(delete);
        // RESTRICT is 23503 up to PostgreSQL 17 and 23001 from 18
        error.SqlState.Should().BeOneOf(PostgresErrorCodes.ForeignKeyViolation, PostgresErrorCodes.RestrictViolation);
        error.ConstraintName.Should().Be(constraint);

        await s.ExecuteAsync("DELETE FROM lawms.documents WHERE id = {document}");
        (await s.ExecuteAsync(delete)).Should().Be(1, "nothing else held the record");
    }

    // ── routings ──

    [Theory]
    [InlineData("routing_sends", "ck_routing_sends_subject_kind")]
    [InlineData("routings", "ck_routings_subject_kind")]
    public async Task A_routing_can_be_about_a_document_but_not_about_an_unknown_kind(string table, string constraint)
    {
        await using var s = await ScenarioAsync();
        (await s.ExecuteAsync(InsertSend("document"))).Should().Be(1);
        (await s.ExecuteAsync(InsertRouting("document"))).Should().Be(1);
        await s.RefusedAsync($"UPDATE lawms.{table} SET subject_kind = 'folder' WHERE subject_id = {{document}}", Check, constraint);
    }

    // ── mapping ──

    [Fact]
    public async Task A_document_is_saved_and_read_back_through_the_model()
    {
        await using var s = await ScenarioAsync();
        await using var db = s.Context();
        var (user, now) = (s.Id("user"), new DateTime(2026, 5, 4, 8, 0, 0, DateTimeKind.Utc));
        var document = Document.Create(2999, 7, new DocumentDraft("Contract draft", s.Id("category"), "Test text", Confidentiality.Restricted,
            DocumentAudiences.Named, DocumentLink.ToWorkItem(s.Id("item")), [s.Id("other")]), user, now);
        var version = DocumentVersion.Create(Guid.NewGuid(), document.Id, 1, "draft.pdf", ".pdf", "pdf", "application/pdf", 10, new string('a', 64),
            "key-7", "First", WorkItemAttachment.ScanClean, "test", user, uploaderIsDepartmentManager: false, now);
        version.Withdraw("Wrong file", user, now).IsSuccess.Should().BeTrue();
        document.PickCurrentVersion([version]);
        db.AddRange(document, version, DocumentActivity.Create(document.Id, DocumentActivityKinds.Added, user, "{}", now));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        db.ChangeTracker.Clear();

        var saved = await db.Documents.Include(d => d.People).SingleAsync(d => d.Id == document.Id, TestContext.Current.CancellationToken);
        saved.Should().BeEquivalentTo(document, o => o.Excluding(d => d.Version));
        saved.Version.Should().BeGreaterThan(0u);
        saved.CurrentVersion.Should().BeNull("a null is stored, not replaced by the column default");
        saved.People.Should().HaveCount(2);
        (await db.DocumentVersions.SingleAsync(v => v.DocumentId == document.Id, TestContext.Current.CancellationToken)).Should().BeEquivalentTo(version);
        (await db.DocumentActivities.CountAsync(a => a.DocumentId == document.Id, TestContext.Current.CancellationToken)).Should().Be(1);

        // Optimistic concurrency: a change behind our back is noticed
        await s.ExecuteAsync("UPDATE lawms.documents SET title = 'Changed' WHERE reference = 'DOC-2999-0007'");
        saved.UpdateDetails("Mine", s.Id("category"), null, now);
        await FluentActions.Awaiting(() => db.SaveChangesAsync()).Should().ThrowAsync<DbUpdateConcurrencyException>();
    }

    [Fact]
    public async Task Every_foreign_key_of_the_document_tables_has_an_index()
    {
        await using var s = await ScenarioAsync();
        (await s.CountAsync("""
            SELECT count(*) FROM pg_constraint c JOIN pg_class t ON t.oid = c.conrelid
             WHERE c.contype = 'f' AND c.connamespace = 'lawms'::regnamespace AND t.relname LIKE 'document%'
            """)).Should().Be(17);
        (await s.CountAsync("""
            SELECT count(*) FROM pg_constraint c JOIN pg_class t ON t.oid = c.conrelid
             WHERE c.contype = 'f' AND c.connamespace = 'lawms'::regnamespace AND t.relname LIKE 'document%'
               AND NOT EXISTS (SELECT 1 FROM pg_index i WHERE i.indrelid = c.conrelid AND i.indkey[0] = c.conkey[1])
            """)).Should().Be(0);
    }

    // ── the migration ──

    [Fact]
    public async Task The_model_has_no_change_without_a_migration() =>
        (await factory.Data.QueryAsync(db => Task.FromResult(db.Database.HasPendingModelChanges()))).Should().BeFalse();

    [Fact]
    public async Task Migration_goes_up_down_and_up_on_an_empty_database() => await OnNewDatabaseAsync(async (db, connection, previous) =>
    {
        var migrator = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync();
        (await DocumentObjectsAsync(connection)).Should().Be(10, "5 tables, 2 functions and 3 triggers");
        await migrator.MigrateAsync(previous);
        (await DocumentObjectsAsync(connection)).Should().Be(0);
        await migrator.MigrateAsync();
        (await DocumentObjectsAsync(connection)).Should().Be(10);
    });

    [Fact]
    public async Task Migration_grants_the_permissions_and_rolls_back_on_a_database_with_rows() => await OnNewDatabaseAsync(async (db, connection, previous) =>
    {
        var migrator = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync(previous);

        await using var source = new NpgsqlConnection(connection);
        await source.OpenAsync();
        var s = new Scenario(source);
        await s.SeedRecordsAsync();
        // Four people with one role each; "custom" copies a system name's rights but is not a system role
        await s.ExecuteAsync("""
            INSERT INTO lawms.roles (id, name, normalized_name, name_en, name_ar, is_system, sort_order, created_at_utc)
            VALUES ({managers}, 'manager', 'MANAGER', 'Manager', 'مدير', true, 1, now()), ({leaders}, 'leader', 'LEADER', 'Supervisor', 'مشرف', true, 2, now()),
                   ({employees}, 'employee', 'EMPLOYEE', 'Employee', 'موظف', true, 3, now()), ({customs}, 'custom', 'CUSTOM', 'Custom', 'مخصص', false, 4, now());
            """);
        foreach (var role in new[] { "manager", "leader", "employee", "custom" })
        {
            await s.ExecuteAsync(InsertUser($"{{{role}}}"));
            await s.ExecuteAsync($"INSERT INTO lawms.user_roles (user_id, role_id) VALUES ({{{role}}}, {{{role}s}})");
        }
        await s.ExecuteAsync(InsertSend("work_item"));
        await s.ExecuteAsync(InsertRouting("work_item"));
        await s.RefusedAsync("UPDATE lawms.routings SET subject_kind = 'document'", Check, "ck_routings_subject_kind");

        string[] expected =
        [
            "employee documents.create Add documents", "leader documents.create Add documents", "leader documents.manage Manage any document",
            "manager documents.create Add documents", "manager documents.delete Delete archived documents", "manager documents.manage Manage any document",
        ];
        const string grants = """
            SELECT r.name || ' ' || c.claim_value || ' ' || c.display_name FROM lawms.role_claims c JOIN lawms.roles r ON r.id = c.role_id
             WHERE c.claim_type = 'permissions' AND c."group" = 'documents'
            """;
        const string stamped = "SELECT count(*) FROM lawms.users WHERE security_stamp <> 'x' AND concurrency_stamp <> 'y'";

        await migrator.MigrateAsync();
        (await s.ListAsync(grants)).Should().BeEquivalentTo(expected);
        (await s.CountAsync(stamped)).Should().Be(3, "the manager, the leader and the employee sign in again");
        (await s.CountAsync($"{stamped} AND id IN ({{custom}}, {{user}}, {{other}})")).Should().Be(0);
        (await s.CountAsync("SELECT count(*) FROM lawms.routings WHERE subject_kind = 'work_item'")).Should().Be(1);

        // A document in use: held, linked, sent and announced
        await s.ExecuteAsync(InsertDocument("'DOC-2999-0001'", 1, "{document}"));
        await s.ExecuteAsync(InsertVersion("1", "'key-1'"));
        await s.ExecuteAsync("""
            UPDATE lawms.documents SET work_item_id = {item}, legal_hold_at_utc = now(), legal_hold_by_id = {user}, legal_hold_reason = 'Claim expected';
            INSERT INTO lawms.document_counters (year, last_value) VALUES (2999, 1);
            """);
        await s.ExecuteAsync(InsertSend("document", "{send2}"));
        await s.ExecuteAsync(InsertRouting("document", "{send2}", "{routing2}", 2));
        await s.ExecuteAsync("""
            INSERT INTO lawms.notifications (id, recipient_user_id, type, category, title, subject_kind, subject_id, created_at_utc)
            VALUES (gen_random_uuid(), {user}, 'document.approved', 'documents', 'Approved', 'document', {document}::text, now()),
                   (gen_random_uuid(), {other}, 'inbox.received', 'inbox', 'New', 'routing', {routing2}::text, now()),
                   (gen_random_uuid(), {other}, 'inbox.received', 'inbox', 'New', 'routing', {routing}::text, now());
            """);

        await migrator.MigrateAsync(previous);
        (await DocumentObjectsAsync(connection)).Should().Be(0);
        (await s.ListAsync(grants)).Should().BeEmpty();
        (await s.CountAsync("SELECT count(*) FROM lawms.routings")).Should().Be(1, "only the one about the work item stays");
        (await s.CountAsync("SELECT count(*) FROM lawms.routing_sends")).Should().Be(1);
        (await s.CountAsync("SELECT count(*) FROM lawms.notifications")).Should().Be(1);
        (await s.CountAsync("SELECT count(*) FROM lawms.work_items")).Should().Be(1);
        foreach (var table in new[] { "routings", "routing_sends" })
        {
            var rule = (await s.ListAsync($"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'ck_{table}_subject_kind'")).Single();
            rule.Should().Contain(OldKinds).And.NotContain("document");
        }
        await s.RefusedAsync("UPDATE lawms.routing_sends SET subject_kind = 'document'", Check, "ck_routing_sends_subject_kind");

        await migrator.MigrateAsync();
        (await s.ListAsync(grants)).Should().BeEquivalentTo(expected);
        (await DocumentObjectsAsync(connection)).Should().Be(10);
    });

    // ── helpers ──

    /// <summary>Runs against a database of its own, dropped afterwards. <c>previous</c> is the migration before AddDocuments.</summary>
    private async Task OnNewDatabaseAsync(Func<ApplicationDbContext, string, string, Task> test)
    {
        var name = "lawms_mig_" + Guid.NewGuid().ToString("N")[..10];
        var server = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = "postgres" }.ConnectionString;
        // No pooling: a pooled session keeps plans of dropped tables
        var connection = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = name, Pooling = false }.ConnectionString;
        await RunAsync(server, $"CREATE DATABASE {name}");
        try
        {
            await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(connection, o => o.MigrationsHistoryTable("__ef_migrations_history", ApplicationDbContext.Schema)).Options);
            var migrations = db.Database.GetMigrations().ToList();
            var added = migrations.FindIndex(m => m.EndsWith("_AddDocuments", StringComparison.Ordinal));
            migrations[added - 1].Should().EndWith("_OneRestrictedLevel");
            await test(db, connection, migrations[added - 1]);
        }
        finally
        {
            await RunAsync(server, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
        }
    }

    private static async Task RunAsync(string connection, string sql)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync();
        await using var command = new NpgsqlCommand(sql, c);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> DocumentObjectsAsync(string connection)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync();
        return await new Scenario(c).CountAsync("""
            SELECT (SELECT count(*) FROM pg_tables WHERE schemaname = 'lawms' AND tablename LIKE 'document%')
                 + (SELECT count(*) FROM pg_proc WHERE pronamespace = 'lawms'::regnamespace AND proname LIKE 'document%')
                 + (SELECT count(*) FROM pg_trigger WHERE tgname LIKE 'trg_document%')
            """);
    }

    private static string InsertUser(string id) => $"""
        INSERT INTO lawms.users (id, user_name, normalized_user_name, email, normalized_email, email_confirmed, phone_number_confirmed,
            two_factor_enabled, lockout_enabled, access_failed_count, first_name_en, last_name_en, first_name_ar, last_name_ar,
            preferred_language, is_active, must_change_password, created_at_utc, security_stamp, concurrency_stamp)
        SELECT u.id, u.n, upper(u.n), u.n, upper(u.n), true, false, false, true, 0, 'Test', 'Employee', 'موظف', 'اختبار', 'ar', true, false, now(), 'x', 'y'
          FROM (SELECT {id} AS id, {id}::text || '@lawms.test' AS n) u
        """;

    private static string InsertDocument(string reference, int number, string id = "gen_random_uuid()") => $$"""
        INSERT INTO lawms.documents (id, reference, reference_year, reference_number, title, category_id, confidentiality, created_by_id,
            created_at_utc, updated_at_utc)
        VALUES ({{id}}, {{reference}}, 2999, {{number}}, 'Test document', {category}, 'internal', {user}, now(), now())
        """;

    private static string InsertVersion(string number, string key, string kind = "'pdf'", string size = "10", string id = "gen_random_uuid()") => $$"""
        INSERT INTO lawms.document_versions (id, document_id, number, original_name, extension, kind, content_type, size_bytes, sha256, storage_key,
            scan_status, uploaded_by_id, uploaded_at_utc)
        VALUES ({{id}}, {document}, {{number}}, 'test.pdf', '.pdf', {{kind}}, 'application/pdf', {{size}}, repeat('a', 64), {{key}}, 'clean', {user}, now())
        """;

    private static string InsertSend(string kind, string id = "{send}") => $$"""
        INSERT INTO lawms.routing_sends (id, subject_kind, subject_id, purpose, from_user_id, recipient_count, created_at_utc)
        VALUES ({{id}}, '{{kind}}', {document}, 'information', {user}, 1, now())
        """;

    private static string InsertRouting(string kind, string send = "{send}", string id = "{routing}", int number = 1) => $$"""
        INSERT INTO lawms.routings (id, reference, reference_year, reference_number, send_id, subject_kind, subject_id, purpose, from_user_id,
            to_user_id, priority, requires_ack, status, created_at_utc)
        VALUES ({{id}}, 'RT-2999-{{number}}', 2999, {{number}}, {{send}}, '{{kind}}', {document}, 'information', {user}, {other}, 'medium', false, 'received', now())
        """;

    /// <summary>Two people, one record of each kind and an internal document (version 1, two people, one activity) without a link.</summary>
    private async Task<Scenario> ScenarioAsync()
    {
        var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync();
        var s = new Scenario(connection, await connection.BeginTransactionAsync());
        await s.SeedRecordsAsync();
        await s.ExecuteAsync(InsertDocument("'DOC-2999-0001'", 1, "{document}"));
        await s.ExecuteAsync(InsertVersion("1", "{version}::text", id: "{version}"));
        await s.ExecuteAsync("""
            INSERT INTO lawms.document_people (document_id, user_id, added_by_id, added_at_utc)
            VALUES ({document}, {user}, {user}, now()), ({document}, {other}, {user}, now());
            INSERT INTO lawms.document_activities (id, document_id, kind, actor_id, occurred_at_utc) VALUES (gen_random_uuid(), {document}, 'added', {user}, now());
            """);
        return s;
    }

    /// <summary>One connection; <c>{name}</c> in the SQL is a uuid that stays the same for that name.</summary>
    private sealed class Scenario(NpgsqlConnection connection, NpgsqlTransaction? transaction = null) : IAsyncDisposable
    {
        private readonly Dictionary<string, Guid> _ids = [];

        public Guid Id(string name) => _ids.TryGetValue(name, out var id) ? id : _ids[name] = Guid.NewGuid();

        public ApplicationDbContext Context()
        {
            var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);
            db.Database.UseTransaction(transaction);
            return db;
        }

        public async Task SeedRecordsAsync()
        {
            await ExecuteAsync(InsertUser("{user}"));
            await ExecuteAsync(InsertUser("{other}"));
            await ExecuteAsync("""
                INSERT INTO lawms.lookup_items (id, list_key, code, name_en, name_ar, created_at_utc)
                SELECT {category}, 'document_categories', 'c' || substr(md5({category}::text), 1, 20), {category}::text, {category}::text, now();
                INSERT INTO lawms.work_items (id, reference, reference_year, reference_number, title, category_id, priority, confidentiality, status, owner_id,
                    created_by_id, start_date, due_date, created_at_utc)
                VALUES ({item}, 'WI-2999-0001', 2999, 1, 'Test item', {category}, 'medium', 'internal', 'open', {user}, {user}, current_date, current_date, now());
                INSERT INTO lawms.tasks (id, reference, reference_year, reference_number, title, type_id, priority, complexity, status, requires_review,
                    rework_count, start_date, created_by_id, created_at_utc)
                VALUES ({task}, 'TSK-2999-0001', 2999, 1, 'Test task', {category}, 'medium', 'simple', 'todo', false, 0, current_date, {user}, now());
                INSERT INTO lawms.reports (id, reference, reference_year, reference_number, title, report_type_id, author_id, level, effective_level, status,
                    version_number, round, returns_count, created_by_id, created_at_utc)
                VALUES ({report}, 'RPT-2999-0001', 2999, 1, 'Test report', {category}, {user}, 'internal', 'internal', 'draft', 1, 0, 0, {user}, now());
                INSERT INTO lawms.correspondence (id, reference, reference_year, reference_number, type, direction, status, subject, party, letter_date,
                    responsible_id, reply_required, created_by_id, created_at_utc)
                VALUES ({letter}, 'COR-2999-0001', 2999, 1, 'incoming', 'received', 'registered', 'Test letter', 'Test Party', current_date, {user}, false, {user}, now());
                """);
        }

        public async Task<int> ExecuteAsync(string sql)
        {
            await using var command = Command(sql);
            return await command.ExecuteNonQueryAsync();
        }

        public async Task<long> CountAsync(string sql)
        {
            await using var command = Command(sql);
            return (long)(await command.ExecuteScalarAsync())!;
        }

        public async Task<List<string>> ListAsync(string sql)
        {
            await using var command = Command(sql);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync())
                rows.Add(reader.GetString(0));
            return rows;
        }

        /// <summary>The statement fails; the rest of the transaction goes on.</summary>
        public async Task<PostgresException> RefusedAsync(string sql, string? sqlState = null, string? constraint = null)
        {
            if (transaction is not null) await transaction.SaveAsync("attempt");
            var error = (await FluentActions.Awaiting(() => ExecuteAsync(sql)).Should().ThrowAsync<PostgresException>()).Which;
            if (transaction is not null) await transaction.RollbackAsync("attempt");
            if (sqlState is not null) error.SqlState.Should().Be(sqlState);
            if (constraint is not null) error.ConstraintName.Should().Be(constraint);
            return error;
        }

        private NpgsqlCommand Command(string sql) =>
            new(System.Text.RegularExpressions.Regex.Replace(sql, @"\{([a-z_]+\d?)\}", m => $"'{Id(m.Groups[1].Value)}'::uuid"), connection, transaction);

        public async ValueTask DisposeAsync()
        {
            if (transaction is not null) await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
